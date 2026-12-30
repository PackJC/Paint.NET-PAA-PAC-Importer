"""Makes the test files in this folder with the converter from DayZ Tools.

    python make_fixtures.py "<DayZ Tools>/Bin/ImageToPAA/ImageToPAA.exe"

The pictures are drawn here, so nothing from the game is in this repository. For every name this writes
<name>.paa, which the converter made from one of the source pictures, and <name>.png, which is how the
converter reads that .paa back. Needs Pillow and numpy. The legacy_* files are not made here: the converter
only writes those formats with a changed TexConvert.cfg.
"""
import pathlib
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor

import numpy as np
from PIL import Image

HERE = pathlib.Path(__file__).parent
WIDTH, HEIGHT = 256, 64
NAMES = {
    "color": ["co", "mask", "mc", "smdi", "dtsmdi", "as", "ads", "cdt"],
    "alpha": ["ca", "mc", "4444", "1555", "88", "dt", "adshq", "sky"],
    "normal": ["nohq", "novhq", "no", "ns"],
    "height": ["nopx"],
}


def smooth_noise(rng, cells):
    grid = rng.random((HEIGHT // cells + 2, WIDTH // cells + 2)).astype(np.float32)
    big = Image.fromarray(grid).resize(((WIDTH // cells + 2) * cells, (HEIGHT // cells + 2) * cells), Image.BICUBIC)
    return np.asarray(big)[:HEIGHT, :WIDTH]


def sources():
    rng = np.random.default_rng(7)
    y, x = np.mgrid[0:HEIGHT, 0:WIDTH]
    base = 0.6 * smooth_noise(rng, 16) + 0.3 * smooth_noise(rng, 4) + 0.1 * rng.random((HEIGHT, WIDTH))
    color = np.stack([base * 1.1, base * 0.8 + 0.1, base * 0.5 + x / WIDTH * 0.2], -1)
    color[(x // 8 + y // 8) % 2 == 0] *= 0.85
    color[8:24, 16:80] = (0.8, 0.1, 0.1)
    color[(x - 180) ** 2 + (y - 32) ** 2 < 400] = (0.1, 0.3, 0.9)
    color = (np.clip(color, 0, 1) * 255).round().astype(np.uint8)
    alpha = np.clip(1.4 - np.hypot((x - 128) / 110, (y - 32) / 30), 0, 1)
    alpha = (alpha * 255).round().astype(np.uint8)
    dy, dx = np.gradient(0.7 * smooth_noise(rng, 16) + 0.3 * smooth_noise(rng, 8))
    normal = np.stack([-dx * 9, -dy * 9, np.ones_like(dx)], -1)
    normal /= np.linalg.norm(normal, axis=-1, keepdims=True)
    normal = ((normal * 0.5 + 0.5) * 255).round().astype(np.uint8)
    return {
        "color": Image.fromarray(color),
        "alpha": Image.fromarray(np.dstack([color, alpha])),
        "normal": Image.fromarray(normal),
        "height": Image.fromarray(np.dstack([normal, (smooth_noise(rng, 8) * 255).clip(0, 255).round().astype(np.uint8)])),
    }


def main(converter):
    pictures = sources()
    for name, picture in pictures.items():
        picture.save(HERE / f"{name}.png", optimize=True)

    def make(job):
        source, suffix = job
        name = f"{source}_{suffix}"
        with tempfile.TemporaryDirectory() as folder:
            folder = pathlib.Path(folder)
            pictures[source].save(folder / f"{name}.png")
            for step in ([f"{name}.png", f"{name}.paa"], [f"{name}.paa", "back.png"]):
                subprocess.run([converter, *step], cwd=folder, stdin=subprocess.DEVNULL, capture_output=True, timeout=30)
            (HERE / f"{name}.paa").write_bytes((folder / f"{name}.paa").read_bytes())
            Image.open(folder / "back.png").save(HERE / f"{name}.png", optimize=True)

    with ThreadPoolExecutor(6) as pool:
        list(pool.map(make, [(s, n) for s, names in NAMES.items() for n in names]))


if __name__ == "__main__":
    main(sys.argv[1])
