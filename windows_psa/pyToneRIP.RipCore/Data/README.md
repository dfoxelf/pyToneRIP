# Происхождение source data

`matrix_2x1_00.txt` … `matrix_2x1_27.txt` вместе содержат точную numeric
`sequence` из Gutenprint 5.3.5 `src/xml/dither/matrix-2x1.xml`: 367×179,
65 693 thresholds uint16. Source XML указывает Robert Krawitz как copyright
holder и распространяет данные по GPL v2 or later. Разбиение относится только
к хранению. Runtime concatenation проверяется SHA-256 по little-endian uint16:
`1dc9749afefba8fc55075f4b6254035cfc718bdc275f47b4da2b165cb9316219`.
