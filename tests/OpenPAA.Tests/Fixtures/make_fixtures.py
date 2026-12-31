"""Makes the test files in this folder: python make_fixtures.py. Needs Pillow and numpy.

Everything is made here. The pictures are drawn by this script, and it writes the .paa and .pac files itself, so
nothing in this folder comes from a game or from another program. For every name there is <name>.paa, and <name>.png
with what that file must look like when it is opened. The .png is worked out here too, without the code of the plugin.
"""
import pathlib
import struct

import numpy as np
from PIL import Image

HERE = pathlib.Path(__file__).parent
WIDTH, HEIGHT = 256, 64
MARKERS = {"dxt1": 0xFF01, "dxt2": 0xFF02, "dxt3": 0xFF03, "dxt4": 0xFF04, "dxt5": 0xFF05,
           "4444": 0x4444, "1555": 0x1555, "88": 0x8080, "8888": 0x8888}

# How much detail maps keep of their contrast, by the longer side of the mipmap. Larger ones keep all of it
CONTRAST = {64: 0.79, 32: 0.745, 16: 0.68, 8: 0.51, 4: 0.29}

# What the stored alpha, red, green and blue contain: 0 to 3 is alpha, red, green or blue of the picture, 4 to 7 the
# same but inverted, 8 only ones and 9 only zeros
AS_IT_IS = (0, 1, 2, 3)
ALPHA_AS_GRAY = (8, 0, 0, 0)
FILES = {
    # name: picture, format, channels, how it gets smaller (see shrink and finish)
    "color_co": ("color", "dxt1", AS_IT_IS, "color"),
    "color_mask": ("color", "dxt1", AS_IT_IS, "data"),
    "color_mc": ("color", "dxt5", AS_IT_IS, "data"),
    "color_cdt": ("color", "dxt1", AS_IT_IS, "fade"),
    "color_smdi": ("color", "dxt1", (8, 8, 2, 3), "data"),
    "color_dtsmdi": ("color", "dxt1", (8, 1, 2, 3), "data"),
    "color_as": ("color", "dxt1", (8, 8, 2, 8), "data"),
    "color_ads": ("color", "dxt1", (8, 8, 2, 3), "data"),
    "alpha_ca": ("alpha", "dxt5", AS_IT_IS, "color"),
    "alpha_mc": ("alpha", "dxt5", AS_IT_IS, "data"),
    "alpha_4444": ("alpha", "4444", AS_IT_IS, "data"),
    "alpha_1555": ("alpha", "1555", AS_IT_IS, "data"),
    "alpha_88": ("alpha", "88", AS_IT_IS, "data"),
    "alpha_dt": ("alpha", "dxt1", ALPHA_AS_GRAY, "fade"),
    "alpha_adshq": ("alpha", "dxt5", (2, 9, 3, 9), "data"),
    "alpha_sky": ("alpha", "dxt5", (6, 1, 4, 3), "data"),
    "normal_nohq": ("normal", "dxt5", (5, 4, 2, 3), "normal"),
    "normal_novhq": ("normal", "dxt5", (5, 8, 2, 8), "normal"),
    "normal_no": ("normal", "dxt1", (8, 1, 2, 3), "normal"),
    "normal_ns": ("normal", "dxt1", AS_IT_IS, "normal"),
    "height_nopx": ("height", "dxt5", (5, 0, 2, 3), "normal"),
    "legacy_tdxt2": ("legacy", "dxt2", AS_IT_IS, "data"),
    "legacy_tdxt3": ("legacy", "dxt3", AS_IT_IS, "data"),
    "legacy_tdxt4": ("legacy", "dxt4", AS_IT_IS, "data"),
    "legacy_targb8888": ("legacy", "8888", AS_IT_IS, "data"),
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


def legacy_source():
    y, x = np.mgrid[0:64, 0:64]
    alpha = np.clip(1.5 - np.hypot(x - 32, y - 32) / 26, 0, 1) * 255
    return Image.fromarray(np.stack([x * 4, 255 - y * 4, (x ^ y) * 4, alpha], -1).round().astype(np.uint8))


def store(picture, channels):
    """Puts the channels of a picture where the format keeps them. Both are in the order red, green, blue, alpha."""
    of_picture = [picture[..., i] for i in (3, 0, 1, 2)]
    ones = np.full(picture.shape[:2], 255, np.uint8)
    stored = [ones if s == 8 else ones * 0 if s == 9 else 255 - of_picture[s & 3] if s & 4 else of_picture[s] for s in channels]
    return np.stack([stored[i] for i in (1, 2, 3, 0)], -1)


def show(stored, channels):
    """The other way round. A color that isn't stored stays white or black, and a picture without alpha is opaque."""
    picture = stored.copy()
    if not {0, 4} & set(channels):
        picture[..., 3] = 255
    for source, place in zip(channels, (3, 0, 1, 2)):
        if source < 8:
            value = stored[..., place]
            picture[..., (3, 0, 1, 2)[source & 3]] = 255 - value if source & 4 else value
    return picture


def to_blocks(channels):
    height, width = channels.shape[:2]
    return channels.reshape(height // 4, 4, width // 4, 4, -1).swapaxes(1, 2).reshape(-1, 16, channels.shape[2]).astype(np.int32)


def from_blocks(blocks, height, width):
    return blocks.reshape(height // 4, width // 4, 4, 4, -1).swapaxes(1, 2).reshape(height, width, -1).astype(np.uint8)


def nearest(palette, values):
    """The number of the palette entry that is closest to each of the 16 values of a block."""
    return ((palette[:, None] - values[:, :, None]) ** 2).sum(-1).argmin(-1)


def pick(palette, chosen):
    return np.take_along_axis(palette, chosen[..., None], 1)


def dxt_try(blocks, ends, halves):
    """Stores the colors of each block with these two ends. With halves, some blocks have one color between them, not two."""
    count = len(blocks)
    red, green, blue = ((ends * (31, 63, 31) + 127.5) // 255).astype(np.int32).transpose(2, 0, 1)
    words = np.sort(red << 11 | green << 5 | blue, 1)[:, ::-1]  # the larger one first means two colors between them
    if halves:
        words[::4] = words[::4, ::-1]
    red, green, blue = words >> 11, words >> 5 & 63, words & 31
    a, b = np.stack([red << 3 | red >> 2, green << 2 | green >> 4, blue << 3 | blue >> 2], -1).transpose(1, 0, 2)
    palette = np.stack([a, b, (2 * a + b + 1) // 3, (a + 2 * b + 1) // 3], 1)
    places = np.tile(np.array([0, 1, 1 / 3, 2 / 3]), (count, 1))
    if halves:
        half = words[:, 0] <= words[:, 1]
        palette[half, 2], places[half, 2] = ((a + b) // 2)[half], 0.5
        palette[half, 3], places[half, 3] = palette[half, 0], 0  # that one would be transparent, so it is never chosen
    chosen = nearest(palette, blocks)
    bits = (chosen.astype(np.uint32) << np.arange(0, 32, 2, dtype=np.uint32)).sum(1).astype("<u4")
    data = np.concatenate([words.astype("<u2").view(np.uint8).reshape(count, 4), bits.view(np.uint8).reshape(count, 4)], 1)
    return data, pick(palette, chosen), np.take_along_axis(places, chosen, 1)


def dxt_colors(blocks, halves):
    """Two colors for each block, and two bits for each pixel."""
    count = len(blocks)
    middle = blocks.mean(1, keepdims=True)
    axis = np.linalg.eigh(np.einsum("nij,nik->njk", blocks - middle, blocks - middle))[1][:, :, -1]
    along = np.einsum("nij,nj->ni", blocks, axis)
    ends = np.stack([blocks[range(count), along.argmax(1)], blocks[range(count), along.argmin(1)]], 1)
    data, colors, places = dxt_try(blocks, ends, halves)
    for _ in range(4):
        # The two ends that fit best with what every pixel chose. Then the pixels choose again
        second = places[..., None]
        first = 1 - second
        aa, ab, bb = (first * first).sum(1), (first * second).sum(1), (second * second).sum(1)
        size = aa * bb - ab * ab
        a, b = (first * blocks).sum(1), (second * blocks).sum(1)
        fitted = np.stack([a * bb - b * ab, b * aa - a * ab], 1) / np.where(size > 1e-6, size, 1)[:, None]
        ends = np.where(size[:, None] > 1e-6, fitted.clip(0, 255), middle)
        new_data, new_colors, places = dxt_try(blocks, ends, halves)
        better = ((new_colors - blocks) ** 2).sum((1, 2)) < ((colors - blocks) ** 2).sum((1, 2))
        data[better], colors[better] = new_data[better], new_colors[better]
    return data, colors


def dxt_smooth_alpha(alpha):
    """Two values for each block, and three bits for each pixel. Some blocks have four values between them, and 0 and 255."""
    count = len(alpha)
    high, low = alpha.max(1), alpha.min(1)
    first, second = high.copy(), low.copy()
    first[::3], second[::3] = low[::3], high[::3]
    six = first <= second
    palette = np.zeros((count, 8), np.int32)
    palette[:, 0], palette[:, 1] = first, second
    for steps, which in ((7, ~six), (5, six)):
        for i in range(1, steps):
            palette[which, i + 1] = (((steps - i) * first + i * second + steps // 2) // steps)[which]
    palette[six, 7] = 255
    chosen = nearest(palette[..., None], alpha[..., None])
    bits = [sum(int(c) << 3 * i for i, c in enumerate(block)).to_bytes(6, "little") for block in chosen]
    data = b"".join(bytes([a, b]) + more for a, b, more in zip(first.tolist(), second.tolist(), bits))
    return np.frombuffer(data, np.uint8).reshape(count, 8), pick(palette[..., None], chosen)


def encode(stored, form):
    """The bytes of one picture, and the channels that are left after the format has made them less precise."""
    height, width = stored.shape[:2]
    if form.startswith("dxt"):
        blocks = to_blocks(stored)
        data, colors = dxt_colors(blocks[..., :3], form == "dxt1")
        if form == "dxt1":
            alpha = np.full_like(colors[..., :1], 255)
        elif form in ("dxt2", "dxt3"):
            levels = (blocks[..., 3] + 8) // 17
            packed = (levels[:, ::2] | levels[:, 1::2] << 4).astype(np.uint8)
            data, alpha = np.concatenate([packed, data], 1), levels[..., None] * 17
        else:
            packed, alpha = dxt_smooth_alpha(blocks[..., 3])
            data = np.concatenate([packed, data], 1)
        return data.tobytes(), from_blocks(np.concatenate([colors, alpha], -1), height, width)

    red, green, blue, alpha = stored.astype(np.int32).transpose(2, 0, 1)
    if form == "8888":
        return stored[..., (2, 1, 0, 3)].tobytes(), stored
    if form == "4444":
        levels = [(c + 8) // 17 for c in (red, green, blue, alpha)]
        words = levels[3] << 12 | levels[0] << 8 | levels[1] << 4 | levels[2]
        left = [c * 17 for c in levels]
    elif form == "1555":
        levels = [(c * 31 + 127) // 255 for c in (red, green, blue)]
        words = (alpha >= 128) << 15 | levels[0] << 10 | levels[1] << 5 | levels[2]
        left = [c << 3 | c >> 2 for c in levels] + [(alpha >= 128) * 255]
    else:
        gray = (red * 299 + green * 587 + blue * 114 + 500) // 1000
        words = alpha << 8 | gray
        left = [gray, gray, gray, alpha]
    return words.astype("<u2").tobytes(), np.stack(left, -1).astype(np.uint8)


def lzss(data):
    """For everything that isn't DXT: eight items after each byte of flags, and the sum of all signed bytes at the end."""
    out, items, seen, at = bytearray(), [], {}, 0
    while at < len(data):
        length = distance = 0
        for start in reversed(seen.get(data[at:at + 3], [])[-16:]):
            if at - start > 4095:
                break
            count = 3
            while count < 18 and at + count < len(data) and data[start + count] == data[at + count]:
                count += 1
            if count > length:
                length, distance = count, at - start
        if length:
            items.append((0, bytes([distance & 255, distance >> 4 & 0xF0 | length - 3])))
        else:
            items.append((1, data[at:at + 1]))
        for i in range(at, at + max(length, 1)):
            seen.setdefault(data[i:i + 3], []).append(i)
        at += max(length, 1)
    for i in range(0, len(items), 8):
        out.append(sum(flag << bit for bit, (flag, _) in enumerate(items[i:i + 8])))
        out += b"".join(item for _, item in items[i:i + 8])
    return bytes(out) + struct.pack("<i", int(np.frombuffer(data, np.int8).sum()))


def lzo(data):
    """LZO1X, for large DXT pictures. Every match says how many literals, up to three, come right after it."""
    out, seen, pairs, at, waiting, patch = bytearray(), {}, {}, 0, 0, None

    def long_number(code, value, most):
        if value <= most:
            out.append(code | value)
            return
        out.append(code)
        value -= most
        while value > 255:
            out.append(0)
            value -= 255
        out.append(value)

    def literals():
        run = data[at - waiting:at]
        if not run:
            return
        if patch is None and waiting <= 238:
            out.append(17 + waiting)
        elif patch is not None and waiting <= 3:
            out[patch] |= waiting
        else:
            long_number(0, waiting - 3, 15)
        out.extend(run)

    while at < len(data):
        length = distance = 0
        for start in reversed(seen.get(data[at:at + 3], [])[-16:]):
            count = 3
            while at + count < len(data) and data[start + count] == data[at + count]:
                count += 1
            if at - start <= 0xBFFF and count > length and (count > 3 or at - start <= 2048 or waiting > 3 and at - start <= 3072):
                length, distance = count, at - start
        if not length and 1 <= waiting <= 3 and 0 < at - pairs.get(data[at:at + 2], -9999) <= 1024:
            length, distance = 2, at - pairs[data[at:at + 2]]
        if not length:
            waiting += 1
            seen.setdefault(data[at:at + 3], []).append(at)
            pairs[data[at:at + 2]] = at
            at += 1
            continue

        literals()
        back = distance - 1
        if length == 2 or length == 3 and distance > 2048:
            back -= 0 if length == 2 else 2048
            patch = len(out)
            out += bytes([(back & 3) << 2, back >> 2])
        elif length <= 8 and distance <= 2048:
            patch = len(out)
            out += bytes([length - 1 << 5 | (back & 7) << 2, back >> 3])
        else:
            far = distance > 0x4000
            back = distance - 0x4000 if far else back
            long_number(16 | back >> 11 & 8 if far else 32, length - 2, 7 if far else 31)
            patch = len(out)
            out += struct.pack("<H", (back & 0x3FFF) << 2)
        for i in range(at, at + length):
            seen.setdefault(data[i:i + 3], []).append(i)
            pairs[data[i:i + 2]] = i
        at += length
        waiting = 0
    literals()
    return bytes(out) + b"\x11\0\0"


def tag(name, data):
    return b"GGAT" + name + struct.pack("<I", len(data)) + data


def write(name, start, palette, average, extra, mipmaps):
    """A mipmap is a pair of its size, as it is in the file, and its bytes."""
    offsets, place = [], len(start) + 2 * 16 + len(extra) + 12 + 64 + 2 + len(palette)
    body = b""
    for size, data in mipmaps:
        offsets.append(place + len(body))
        body += size + len(data).to_bytes(3, "little") + data
    tags = tag(b"CGVA", bytes(average)) + tag(b"CXAM", b"\xff" * 4) + extra + tag(b"SFFO", struct.pack("<16I", *offsets, *[0] * (16 - len(offsets))))
    (HERE / name).write_bytes(start + tags + struct.pack("<H", len(palette) // 3) + palette + body + bytes(6))


def to_light(value):
    value = value / 255
    return np.where(value <= 0.04045, value / 12.92, ((value + 0.055) / 1.055) ** 2.4)


def from_light(light):
    return 255 * np.where(light <= 0.0031308, light * 12.92, 1.055 * light.clip(0) ** (1 / 2.4) - 0.055)


def shrink(level, rule):
    """Half the size. Every pixel is the average of four, and in color textures those with more alpha count for more."""
    four = np.stack([level[y::2, x::2] for y in (0, 1) for x in (0, 1)])
    weights = four[..., 3:] if rule == "color" else np.ones_like(four[..., 3:])
    weights = np.where(weights.sum(0) > 0, weights, 1)
    return np.concatenate([(four[..., :3] * weights).sum(0) / weights.sum(0), four[..., 3:].mean(0)], -1)


def finish(level, rule, contrast):
    """From the numbers to calculate with to a picture. Normals get back to full length, and details fade to gray."""
    colors = level[..., :3]
    if rule == "color":
        colors = from_light(colors)
    elif rule == "normal":
        colors = colors - 127.5
        colors = 127.5 + colors * 127.5 / np.linalg.norm(colors, axis=-1, keepdims=True).clip(1)
    elif rule == "fade":
        colors = 128 + (colors - 128) * contrast
    return (np.concatenate([colors, level[..., 3:]], -1) + 0.5).clip(0, 255).astype(np.uint8)


def average_color(picture, rule):
    """Blue, green, red and alpha. Color textures are averaged as light, and darkened where they are see-through."""
    alpha = picture[..., 3:] / 255
    colors = to_light(picture[..., :3]) * alpha if rule == "color" else picture[..., :3]
    mean = (colors * alpha).sum((0, 1)) / alpha.sum()
    mean = from_light(mean) if rule == "color" else mean
    return [round(float(v)) for v in (*mean[::-1], alpha.mean() * 255)]


def make(name, picture, form, channels, rule):
    picture = np.asarray(picture.convert("RGBA"))
    average = average_color(picture, "data" if rule == "fade" else rule)
    extra = b""
    if picture[..., 3].min() < 255:
        extra += tag(b"GALF", struct.pack("<I", 2 if form in ("dxt1", "1555") else 1))
    if channels != AS_IT_IS:
        extra += tag(b"ZIWS", bytes(channels))
    if channels == ALPHA_AS_GRAY:
        # Detail maps (_dt) are drawn in alpha. They open as the opaque gray picture that is stored
        picture = np.dstack([picture[..., 3]] * 3 + [np.full(picture.shape[:2], 255, np.uint8)])
        channels = AS_IT_IS

    level = picture.astype(np.float64)
    if rule == "color":
        level[..., :3] = to_light(level[..., :3])
    smallest = 4 if form.startswith("dxt") else 1
    mipmaps = []
    while True:
        height, width = level.shape[:2]
        data, left = encode(store(finish(level, rule, CONTRAST.get(max(height, width), 1)), channels), form)
        if not mipmaps:
            Image.fromarray(show(left, channels)).save(HERE / f"{name}.png", optimize=True)
        packed = form.startswith("dxt") and width >= 256
        data = lzo(data) if packed else data if form.startswith("dxt") else lzss(data)
        mipmaps.append((struct.pack("<HH", width | (0x8000 if packed else 0), height), data))
        if min(height, width) <= smallest:
            break
        level = shrink(level, rule)
    write(f"{name}.paa", struct.pack("<H", MARKERS[form]), b"", average, extra, mipmaps)


def make_palette_files():
    """The oldest kind: up to 256 colors, and a number for every pixel. It has no marker at the start."""
    picture = legacy_source().convert("RGB").quantize(64, dither=Image.Dither.NONE)
    colors = np.array(picture.getpalette()[:64 * 3], np.uint8).reshape(-1, 3)
    level = np.asarray(picture)
    Image.fromarray(colors[level]).save(HERE / "legacy_tp8.png", optimize=True)
    average = [*colors[level].reshape(-1, 3).mean(0).round().astype(int)[::-1].tolist(), 255]
    mipmaps = []
    while True:
        # A size that no texture has says that LZSS follows, and then comes the real size
        mipmaps.append((struct.pack("<HHHH", 1234, 8765, level.shape[1], level.shape[0]), lzss(level.tobytes())))
        if level.shape[0] == 1:
            break
        level = level[::2, ::2]
    for name in ("legacy_tp8.paa", "legacy_tp8.pac"):
        write(name, b"", colors[:, ::-1].tobytes(), average, b"", mipmaps)


def main():
    pictures = sources()
    for name, picture in pictures.items():
        picture.save(HERE / f"{name}.png", optimize=True)
    pictures["legacy"] = legacy_source()
    for name, (picture, *how) in FILES.items():
        make(name, pictures[picture], *how)
    make_palette_files()


if __name__ == "__main__":
    main()
