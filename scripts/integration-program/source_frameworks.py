"""Where the release proofs learn which target frameworks the packed source ships.

The expected framework list comes from the source tree being packed, never from the produced packages: reading
lib/ folders back out of a nupkg would let a package that lost a framework define its own expectation.

* source_frameworks(root): the product default TargetFrameworks of a source checkout (core, extensions and studio
  src/Directory.Build.props must agree).
* manifest_frameworks(manifest): the same list for scripts that only hold a package inventory. The inventory rows
  are evaluated from the source at source_commit, and the Elsa package carries the product default.

Per-package expectations are the evaluated TargetFrameworks of each package row, so a package that deliberately
differs from the product default (the MySQL providers ship lib/net9.0 plus a buildTransitive/net10.0 guard) needs no
special case in the proofs.
"""

from __future__ import annotations

from pathlib import Path
import re
import xml.etree.ElementTree as ET

PRODUCT_PROPS = (
    "core/src/Directory.Build.props",
    "extensions/src/Directory.Build.props",
    "studio/src/Directory.Build.props",
)
CORE_PACKAGE_ID = "Elsa"
TFM = re.compile(r"net[0-9]+\.[0-9]+")


def _checked(frameworks: list[str], origin: str) -> tuple[str, ...]:
    if not frameworks or not all(TFM.fullmatch(item) for item in frameworks) or len(set(frameworks)) != len(frameworks):
        raise ValueError(f"{origin} does not list a clean set of net<major>.<minor> target frameworks: {frameworks}")
    return tuple(frameworks)


def props_frameworks(path: Path) -> tuple[str, ...]:
    """TargetFrameworks declared by one Directory.Build.props."""
    values = [element.text or "" for element in ET.parse(path).getroot().iter() if element.tag == "TargetFrameworks"]
    if len(values) != 1:
        raise ValueError(f"{path} must declare TargetFrameworks exactly once")
    return _checked([item.strip() for item in values[0].split(";") if item.strip()], str(path))


def source_frameworks(root: Path) -> tuple[str, ...]:
    """The product default TargetFrameworks of the source checkout at root."""
    found = {relative: props_frameworks(root / relative) for relative in PRODUCT_PROPS}
    if len(set(found.values())) != 1:
        raise ValueError(f"Product Directory.Build.props disagree on TargetFrameworks: {found}")
    return next(iter(found.values()))


def manifest_frameworks(manifest: dict) -> tuple[str, ...]:
    """The product default TargetFrameworks recorded by a package inventory evaluated from source."""
    rows = [row for row in manifest.get("packages", []) if row.get("id") == CORE_PACKAGE_ID]
    if len(rows) != 1:
        raise ValueError(f"Manifest must list the {CORE_PACKAGE_ID} package once to define the product frameworks")
    return _checked(list(rows[0].get("frameworks", [])), f"Manifest package {CORE_PACKAGE_ID}")
