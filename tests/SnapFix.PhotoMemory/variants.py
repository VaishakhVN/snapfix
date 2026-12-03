"""The costlier encodings a sender could choose, which SkiaSharp cannot write. Needs Pillow. Run before measure.sh."""
import io, os, random
from PIL import Image

W, H, LIMIT = 7296, 5472, 10 * 1024 * 1024
exif = Image.Exif(); exif[0x0112] = 6  # stored on its side

def image(noise):
    base = Image.linear_gradient("L").resize((W, H)).convert("RGB")
    if noise:
        base.paste(Image.frombytes("RGB", (W, noise), random.Random(1).randbytes(W * noise * 3)), (0, 0))
    return base

def largest(**options):
    low, high, best = 0, H, None
    while high - low > 16:
        noise = (low + high) // 2
        out = io.BytesIO(); image(noise).save(out, exif=exif, **options)
        if out.tell() <= LIMIT: low, best = noise, out.getvalue()
        else: high = noise
    return best

os.makedirs("out/photos", exist_ok=True)
for name, options in {
    "jpeg-progressive": dict(format="JPEG", quality=90, progressive=True, subsampling=0),
    "webp-lossless": dict(format="WEBP", lossless=True, quality=0, method=0),
}.items():
    data = largest(**options)
    open(f"out/photos/{name}.bin", "wb").write(data)
    print(name, len(data))
