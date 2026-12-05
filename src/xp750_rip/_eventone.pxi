# Copyright (C) 2002-2003 Mark Tomlinson
# Copyright (C) 2026 Alexander Eichhorn
# SPDX-License-Identifier: GPL-3.0-only
# Port of the Gutenprint EvenTone kernel used by VirageRIP, originally
# distributed under GPL-2.0-or-later. The algorithm is by Raph Levien.

def eventone_band_kernel(
    const source_code_t[:, :, :] codes, const u16[:, ::1] luts,
    const u16[:, ::1] drop_table, const u16[:, ::1] matrix,
    cnp.int32_t[:, ::1] error, cnp.int32_t[:, :, ::1] distance,
    int canvas_width, int bit_depth, int left, int first_y, int phase_x,
    int step_x, int step_y, int distance_weight, int empty_rows,
):
    """Render a band, continuing its error and nearest-dot state in place."""
    cdef int channels = <int>codes.shape[0], rows = <int>codes.shape[1], width = <int>codes.shape[2]
    cdef int matrix_height = <int>matrix.shape[0], matrix_width = <int>matrix.shape[1]
    cdef int stride = canvas_width // 8
    cdef object packed = np.zeros((channels, bit_depth, rows, stride), dtype=np.uint8)
    cdef u8[:, :, :, ::1] output = packed
    cdef cnp.int32_t[::1] residual = np.zeros(channels, dtype=np.int32)
    cdef int row, x, channel, bit_plane, direction, end, pos, byte_pos, mask, error_pos
    cdef int tone, fraction, adjusted, threshold, common_error, choice, horizontal, vertical
    cdef int matrix_x, matrix_y, value
    cdef bint blank

    with nogil:
        for row in range(rows):
            blank = True
            for channel in range(channels):
                for x in range(width):
                    if luts[channel, codes[channel, row, x]] != 0:
                        blank = False
                        break
                if not blank:
                    break

            # Match the source engine's blank-row policy. Its first three
            # empty rows still propagate residual error; the fourth clears the
            # original width of the padded error storage. Nearest-dot history
            # deliberately survives the skip. Neither state is reset per band.
            if blank:
                if empty_rows < 5:
                    empty_rows += 1
                if empty_rows == 4:
                    for channel in range(channels):
                        for x in range(width):
                            error[channel, x] = 0
                if empty_rows >= 4:
                    continue
            else:
                empty_rows = 0

            for channel in range(channels):
                residual[channel] = 0
            # The Gutenprint scan starts from the right on even lines.
            direction = 1 if (first_y + row) & 1 else -1
            x = 0 if direction == 1 else width - 1
            end = width if direction == 1 else -1
            matrix_y = 0
            if matrix_height:
                matrix_y = (first_y + row) % matrix_height
                if matrix_y < 0:
                    matrix_y += matrix_height

            while x != end:
                pos = x + left
                byte_pos = pos >> 3
                mask = 128 >> (pos & 7)
                error_pos = x + 32
                common_error = 0
                threshold = 32768
                if matrix_width:
                    matrix_x = (phase_x + x) % matrix_width
                    if matrix_x < 0:
                        matrix_x += matrix_width
                    # Hybrid uses a single ordered perturbation for all inks
                    # at this pixel. The ordinary EvenTone threshold is fixed.
                    threshold += (matrix[matrix_y, matrix_x] >> 4) - 2048

                for channel in range(channels):
                    # Each distance entry holds the squared distance to the
                    # nearest known dot and the increments needed to move it
                    # one pixel right/left or down. The extra column represents
                    # the running horizontal state from the previous pixel.
                    horizontal = distance[channel, 0, width] + distance[channel, 1, width]
                    if horizontal <= distance[channel, 0, x]:
                        distance[channel, 0, width] = horizontal
                        distance[channel, 1, width] += 2 * step_x
                    else:
                        distance[channel, 0, width] = distance[channel, 0, x]
                        distance[channel, 1, width] = distance[channel, 1, x]
                        distance[channel, 2, width] = distance[channel, 2, x]

                    # Evaluate the target *between* its two neighbouring
                    # physical drop sizes. The remaining demand is represented
                    # in 0..65535 units regardless of the interval's volume.
                    tone = luts[channel, codes[channel, row, x]]
                    fraction = drop_table[tone, 2]
                    residual[channel] += 2 * fraction + (error[channel, error_pos] + 8) / 16
                    adjusted = residual[channel] - fraction
                    if adjusted >= 65535:
                        adjusted = 65535
                    elif adjusted <= 0 or fraction == 0:
                        adjusted = 0
                    else:
                        # The positive distance term favours a dot far from
                        # its neighbours; the inverse-demand term lowers the
                        # score for sparse tones, where wider gaps are normal.
                        adjusted += distance[channel, 0, width] * distance_weight - (256 * 65535) / fraction
                        if adjusted < 0:
                            adjusted = 0
                        elif adjusted > 65535:
                            adjusted = 65535
                    common_error += adjusted
                    choice = drop_table[tone, 0]
                    if common_error >= threshold:
                        # Share the threshold across inks in logical order.
                        # Charging an upper drop reduces the accumulated score
                        # seen by the next ink at the same raster position.
                        common_error -= 65535
                        residual[channel] -= 131070
                        choice = drop_table[tone, 1]
                        distance[channel, 0, width] = 0
                        distance[channel, 1, width] = step_x
                        distance[channel, 2, width] = step_y
                    for bit_plane in range(bit_depth):
                        if choice & (1 << bit_plane):
                            output[channel, bit_plane, row, byte_pos] |= <u8>mask

                    # Leave the closer dot as a candidate for the next row.
                    vertical = distance[channel, 0, x] + distance[channel, 2, x]
                    value = distance[channel, 0, width] + distance[channel, 2, width]
                    if value < vertical:
                        vertical = value
                        distance[channel, 1, x] = distance[channel, 1, width]
                        distance[channel, 2, x] = distance[channel, 2, width]
                    distance[channel, 2, x] += 2 * step_y
                    distance[channel, 0, x] = min(vertical, 65535)

                    # Serpentine 7/16 forward and 3/16, 5/16, 1/16 into the
                    # next row. Signed division truncates toward zero here,
                    # as in the original C kernel, including negative errors.
                    value = residual[channel]
                    error[channel, error_pos] = value * 3
                    error[channel, error_pos - direction] += value * 5
                    error[channel, error_pos - 2 * direction] += value
                    residual[channel] -= (value * 9) / 16
                x += direction
    return packed, empty_rows
