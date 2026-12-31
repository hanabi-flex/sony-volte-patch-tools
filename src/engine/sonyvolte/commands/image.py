from __future__ import annotations

from .. import bootimage, images
from ..context import Context
from ..contract import Outcome
from ..table import write_table


def inspect(context: Context) -> Outcome:
    path, stock_path = context.options["--file"], context.options.get("--stock")
    stock = images.read_stock(stock_path, context.control) if stock_path else None
    image, details = images.inspect(path, context.control)
    return Outcome(
        data={
            "isBootImage": image.is_boot_image,
            "magisk": details.has_magisk,
            "stockMatch": stock.is_origin(details.stock_sha1) if stock else None,
            "hasKernel": details.has_kernel,
            "avbHashMatch": details.matches_avb_hash,
            "avbSigned": details.is_avb_signed,
            "avbDigest": details.avb_digest,
            "securityPatch": details.security_patch,
            "pathBuild": bootimage.find_build(path),
            "bytes": image.size,
            "sha256": image.sha256,
        }
    )


def show(context: Context, outcome: Outcome) -> None:
    text, data = context.strings, outcome.data
    path = context.options["--file"]
    rows = [(text("history.field.input.file"), f"{path.name} ({data['bytes']:,} B)"), ("SHA-256", data["sha256"])]
    for key, name in (("cli.device.patch", "securityPatch"), ("cli.device.build", "pathBuild")):
        if data[name]:
            rows.append((text(key), data[name]))
    write_table(context.output, rows)
    if not data["isBootImage"]:
        context.output.notice(text("adv.flash.file.notboot"))
    if data["stockMatch"] is False:
        context.output.notice(text("root.patched.check.mismatch"))
