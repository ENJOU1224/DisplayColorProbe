from pathlib import Path

from PIL import Image, ImageCms, ImageDraw


ROOT = Path(__file__).resolve().parent
SRGB_ICC = Path("/usr/share/color/icc/colord/sRGB.icc")
ADOBE_RGB_ICC = Path("/usr/share/color/icc/colord/AdobeRGB1998.icc")

SIZE = (1800, 900)
PANEL_W = 520
PANEL_H = 520
TOP = 220
LEFTS = (70, 640, 1210)


def load_profile_bytes(path: Path) -> bytes:
    return path.read_bytes()


def convert_rgb(rgb: tuple[int, int, int], src_icc: Path, dst_icc: Path) -> tuple[int, int, int]:
    src = Image.new("RGB", (1, 1), rgb)
    dst = ImageCms.profileToProfile(src, str(src_icc), str(dst_icc), outputMode="RGB")
    return dst.getpixel((0, 0))


def draw_square(draw: ImageDraw.ImageDraw, box: tuple[int, int, int, int], fill: tuple[int, int, int]) -> None:
    draw.rounded_rectangle(box, radius=54, fill=fill)


def draw_circle(draw: ImageDraw.ImageDraw, box: tuple[int, int, int, int], fill: tuple[int, int, int]) -> None:
    draw.ellipse(box, fill=fill)


def build_wide_gamut_sheet() -> Image.Image:
    img = Image.new("RGB", SIZE, (18, 22, 25))
    draw = ImageDraw.Draw(img)

    panels = [
        {
            "bg": (0, 255, 0),
            "fg": convert_rgb((0, 255, 0), SRGB_ICC, ADOBE_RGB_ICC),
            "shape": "square",
        },
        {
            "bg": (0, 255, 255),
            "fg": convert_rgb((0, 255, 255), SRGB_ICC, ADOBE_RGB_ICC),
            "shape": "circle",
        },
        {
            "bg": (255, 255, 0),
            "fg": convert_rgb((255, 255, 0), SRGB_ICC, ADOBE_RGB_ICC),
            "shape": "square",
        },
    ]

    for left, panel in zip(LEFTS, panels):
        panel_box = (left, TOP, left + PANEL_W, TOP + PANEL_H)
        draw.rounded_rectangle(panel_box, radius=64, fill=panel["bg"])

        inset = 128
        shape_box = (left + inset, TOP + inset, left + PANEL_W - inset, TOP + PANEL_H - inset)
        if panel["shape"] == "circle":
            draw_circle(draw, shape_box, panel["fg"])
        else:
            draw_square(draw, shape_box, panel["fg"])

    return img


def convert_image(img: Image.Image, src_icc: Path, dst_icc: Path) -> Image.Image:
    return ImageCms.profileToProfile(img, str(src_icc), str(dst_icc), outputMode="RGB")


def collapse_shapes_to_background(wide_img: Image.Image) -> Image.Image:
    return convert_image(wide_img, ADOBE_RGB_ICC, SRGB_ICC)


def main() -> None:
    wide = build_wide_gamut_sheet()
    srgb_reference = collapse_shapes_to_background(wide)

    wide.save(
        ROOT / "adobergb_endpoint_sheet.png",
        icc_profile=load_profile_bytes(ADOBE_RGB_ICC),
        optimize=False,
    )
    srgb_reference.save(
        ROOT / "srgb_flat_reference.png",
        icc_profile=load_profile_bytes(SRGB_ICC),
        optimize=False,
    )


if __name__ == "__main__":
    main()
