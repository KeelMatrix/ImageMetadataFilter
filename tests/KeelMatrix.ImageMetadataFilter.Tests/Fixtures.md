# Test fixtures

The six baseline and restart JPEGs use an original 96 × 64 RGB ramp (red = 3x, green = 5y, blue = 7(x+y), modulo 256). Pillow 13 encoded the source at quality 87, with restart rows enabled for the restart pair. Each fill variant inserts three FF bytes immediately before the named marker. The progressive JPEG and RGB PNG are Pillow re-encodings of the synthetic baseline. TIFF fixtures are original little- and big-endian tag records with synthetic values, private markers and intentional malformed variants. These fixtures are distributed under the repository MIT license.
