# Copyright (C) 2026 Alexander Eichhorn
# SPDX-License-Identifier: GPL-3.0-only

"""Bounded streaming adapter for the VirageRIP/Gutenprint EvenTone kernel."""

from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass
from functools import lru_cache
from math import sqrt

import numpy as np

from xp750_rip.contone import LogicalChannelId, UINT16_MAX
from xp750_rip.dither.ordered import GutenprintDropModel, OrderedDitherMatrix, load_gutenprint_matrix
from xp750_rip.halftone import LogicalDotPlane


@lru_cache(maxsize=8)
def _drop_table(drops: GutenprintDropModel) -> np.ndarray:
    """Map demand to lower code, upper code and fractional upper-drop demand."""
    volumes = np.array([drop.value for drop in drops.endpoints], dtype=np.int64)
    codes = np.array([drop.bits for drop in drops.endpoints], dtype=np.uint16)
    values = np.arange(UINT16_MAX + 1, dtype=np.int64)
    upper = np.minimum(np.searchsorted(volumes, values, side="right"), len(volumes) - 1)
    lower = upper - 1
    # EvenTone diffuses the error inside the local drop-size interval. This is
    # distinct from diffusing an error expressed in absolute ink volume. Keep
    # the original wire codes, including gaps when a zero-size option is absent.
    fraction = (np.minimum(values, volumes[upper]) - volumes[lower]) * UINT16_MAX
    fraction //= volumes[upper] - volumes[lower]
    return np.column_stack((codes[lower], codes[upper], fraction)).astype(np.uint16)


@lru_cache(maxsize=6)
def _matrix(aspect: int, transpose: bool) -> OrderedDitherMatrix:
    # Gutenprint uses its aspect-aware Ordered matrix as a small threshold
    # perturbation. Map the unrepresented 3:1 ratio to 4:1, as it does. For
    # wider pyToneRIP-specific ratios, use the widest available standard tile.
    standard = load_gutenprint_matrix(f"matrix-{aspect}x1")
    return standard.transposed() if transpose else standard


@dataclass(frozen=True, slots=True)
class EvenToneDither:
    drops: GutenprintDropModel
    dpi_x: int
    dpi_y: int
    hybrid: bool = False

    def __post_init__(self) -> None:
        if self.dpi_x <= 0 or self.dpi_y <= 0:
            raise ValueError("EvenTone requires positive horizontal and vertical DPI")

    @property
    def matrix_id(self) -> str | None:
        if not self.hybrid:
            return None
        aspect = max(self.dpi_x, self.dpi_y) // min(self.dpi_x, self.dpi_y)
        aspect = 4 if aspect >= 3 else aspect
        return f"matrix-1x{aspect}" if self.dpi_y // self.dpi_x > 1 else f"matrix-{aspect}x1"

    @property
    def matrix(self) -> OrderedDitherMatrix | None:
        if not self.hybrid:
            return None
        aspect = max(self.dpi_x, self.dpi_y) // min(self.dpi_x, self.dpi_y)
        return _matrix(4 if aspect >= 3 else aspect, self.dpi_y // self.dpi_x > 1)

    def iter_bands(
        self,
        sources: Mapping[LogicalChannelId, Sequence[bytes]],
        luts: Mapping[str, tuple[int, ...]],
        inks: tuple[LogicalChannelId, ...],
        *,
        canvas_width: int,
        x: int = 0,
        y: int = 0,
        band_rows: int = 256,
        cancel_check: Callable[[], None] | None = None,
    ):
        """Yield packed multi-ink bands without resetting the diffusion state."""
        from xp750_rip._cython_kernels import eventone_band_kernel

        if not inks or len(set(inks)) != len(inks):
            raise ValueError("EvenTone requires unique selected logical inks")
        first_source = sources[inks[0]]
        height = len(first_source)
        lut_length = len(luts[inks[0].value])
        if lut_length not in (256, 65536):
            raise ValueError("EvenTone requires an 8- or 16-bit QTR input LUT")
        bytes_per_sample = 1 if lut_length == 256 else 2
        width, extra = divmod(len(first_source[0]), bytes_per_sample) if height else (0, 0)
        if (extra or not width or band_rows <= 0 or canvas_width % 8
                or x < 0 or y < 0 or x + width > canvas_width):
            raise ValueError("Invalid EvenTone raster or canvas dimensions")
        if any(len(sources[ink]) != height for ink in inks):
            raise ValueError("EvenTone ink sources must have equal heights")
        if any(len(luts[ink.value]) != lut_length or
               any(not 0 <= value <= UINT16_MAX for value in luts[ink.value]) for ink in inks):
            raise ValueError("Invalid EvenTone QTR LUT")
        curves = np.asarray([luts[ink.value] for ink in inks], dtype=np.uint16)

        # A physical pixel can be rectangular. Weight its squared distance
        # along each axis using the source engine's integer DPI ratio.
        aspect_x = max(1, self.dpi_y // self.dpi_x)
        aspect_y = max(1, self.dpi_x // self.dpi_y)
        step_x, step_y = aspect_x**2, aspect_y**2
        distance_weight = int(256 * sqrt(3) / (2 * aspect_x * aspect_y))
        screen = self.matrix
        matrix = (np.asarray(screen.thresholds, dtype=np.uint16).reshape(screen.height, screen.width)
                  if screen is not None else np.empty((0, 0), dtype=np.uint16))

        # Error uses the original 32 guard cells on each end, so the two
        # behind-the-scan writes remain valid even for a one-pixel image.
        # The distance arrays carry the previous row and the running pixel
        # candidate. A fresh iterator gives a fresh page for every replay.
        errors = np.zeros((len(inks), (width + 7) // 8 * 8 + 64), dtype=np.int32)
        distances = np.zeros((len(inks), 3, width + 1), dtype=np.int32)
        distances[:, 1, :] = step_x
        distances[:, 2, :] = step_y
        drops = _drop_table(self.drops)
        empty_rows = 0
        shared_source = all(sources[ink] is first_source for ink in inks)
        dtype = np.uint8 if bytes_per_sample == 1 else np.uint16
        row_budget = len(inks) * (width * bytes_per_sample + self.drops.bit_depth * canvas_width // 8)
        band_rows = min(band_rows, max(1, 32 * 1024 * 1024 // row_budget))

        def read_codes(source, start, end):
            rows = [source[row] for row in range(start, end)]
            if any(len(row) != width * bytes_per_sample for row in rows):
                raise ValueError("EvenTone ink source rows must have equal widths")
            return np.frombuffer(b"".join(rows), dtype=dtype).reshape(end - start, width)

        for start in range(0, height, band_rows):
            if cancel_check is not None:
                cancel_check()
            end = min(start + band_rows, height)
            if shared_source:
                # Ordinary grayscale printing uses one input row for every
                # ink. Broadcast the values but give each ink its own LUT.
                codes = np.broadcast_to(read_codes(first_source, start, end), (len(inks), end - start, width))
            else:
                codes = np.stack([read_codes(sources[ink], start, end) for ink in inks])
            packed, empty_rows = eventone_band_kernel(
                codes, curves, drops, matrix, errors, distances, canvas_width,
                # Virage starts scanning and indexing the matrix at the image origin.
                self.drops.bit_depth, x, start, 0,
                step_x, step_y, distance_weight, empty_rows,
            )
            yield start, dict(zip(inks, packed, strict=True))

    def dither_channels_placed(
        self, sources, luts, inks, *, canvas_width: int, canvas_height: int, x: int = 0, y: int = 0,
    ) -> tuple[LogicalDotPlane, ...]:
        """Keep the same algorithm for the legacy full-canvas print path."""
        height = len(sources[inks[0]]) if inks else 0
        if canvas_height <= 0 or y < 0 or y + height > canvas_height or canvas_width <= 0 or canvas_width % 8:
            raise ValueError("EvenTone source exceeds the raster canvas")
        output = {ink: np.zeros((self.drops.bit_depth, canvas_height, canvas_width // 8),
                                dtype=np.uint8) for ink in inks}
        for start, band in self.iter_bands(sources, luts, inks, canvas_width=canvas_width, x=x, y=y):
            for ink, packed in band.items():
                output[ink][:, y + start:y + start + packed.shape[1]] = packed
        return tuple(LogicalDotPlane(ink, canvas_width, tuple(
            tuple(row.tobytes() for row in plane) for plane in output[ink]
        )) for ink in inks)

    def dither_qtr_codes_placed(self, code_rows, qtr_lut, *, identity, **placement):
        return self.dither_channels_placed(
            {identity: code_rows}, {identity.value: qtr_lut}, (identity,), **placement,
        )[0]
