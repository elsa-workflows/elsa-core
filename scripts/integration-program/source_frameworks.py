"""Where the release proofs learn which target frameworks the packed source ships.

The expected framework list comes from the source tree being packed, never from the produced packages: reading
lib/ folders back out of a nupkg would let a package that lost a framework define its own expectation.

* source_frameworks(root): the product default TargetFrameworks of a source checkout (core, extensions and studio
  src/Directory.Build.props must agree).
* manifest_frameworks(manifest): the same list for scripts that only hold a package inventory. The inventory rows
  are evaluated from the source at source_commit, and the Elsa package carries the product default.

* expected_package_frameworks(package_id, actual, product): every packed package is expected to target the product
  set. A package may differ only through FRAMEWORK_EXCEPTIONS below; any other difference fails closed, so a csproj
  that narrows its TargetFrameworks cannot lower its own expectation.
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

# Reviewed exceptions to the product framework set, keyed by that product set so each release line states its own
# real shape and any other deviation fails closed. All entries are the MySQL providers: Pomelo has no EF Core 10
# release yet. Remove the entries once Pomelo ships EF Core 10 support.
_MYSQL_CORE = (
    "Elsa.AI.Persistence.EFCore.MySql",
    "Elsa.ExternalAuthentication.Persistence.EFCore.MySql",
    "Elsa.Persistence.EFCore.MySql",
    "Elsa.Secrets.Persistence.EFCore.MySql",
    "Elsa.UserTasks.Persistence.EFCore.MySql",
)
_MYSQL_EXTENSIONS = ("Elsa.Agents.Persistence.EFCore.MySql", "Elsa.Scheduling.Quartz.EFCore.MySql")
FRAMEWORK_EXCEPTIONS: dict[tuple[str, ...], dict[str, tuple[str, ...]]] = {
    # release/3.10.0, release/3.11.0 and main before the net8 drop: the core MySQL providers skip net10.0.
    ("net8.0", "net9.0", "net10.0"): {package: ("net8.0", "net9.0") for package in _MYSQL_CORE},
    # After the net8 drop: all seven MySQL providers ship net9.0 only, plus the guard asset below.
    ("net9.0", "net10.0"): {package: ("net9.0",) for package in _MYSQL_CORE + _MYSQL_EXTENSIONS},
}
# The net10.0 guard a listed package may carry for a framework it does not ship (MySqlNet10Guard.targets).
GUARD_ASSET = "buildTransitive/net10.0/{package}.targets"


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


def expected_package_frameworks(package_id: str, actual: list[str] | tuple[str, ...],
                                product: tuple[str, ...]) -> tuple[str, ...]:
    """The frameworks package_id must target: the product set, or its reviewed exception. Fails closed otherwise."""
    expected = FRAMEWORK_EXCEPTIONS.get(tuple(product), {}).get(package_id, tuple(product))
    if set(actual) != set(expected) or len(set(actual)) != len(actual):
        raise ValueError(f"Package {package_id} targets {list(actual)} but the expected set is {list(expected)} "
                         f"(product {list(product)}); deviations need a reviewed entry in source_frameworks.FRAMEWORK_EXCEPTIONS")
    return expected


def allowed_guard_assets(package_id: str, actual: list[str] | tuple[str, ...], product: tuple[str, ...]) -> set[str]:
    """Build assets a listed package may carry for product frameworks it does not ship."""
    if package_id not in FRAMEWORK_EXCEPTIONS.get(tuple(product), {}) or "net10.0" in actual or "net10.0" not in product:
        return set()
    return {GUARD_ASSET.format(package=package_id)}
