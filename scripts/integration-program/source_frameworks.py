"""Where the release proofs learn which target frameworks the packed source ships.

The expected framework list comes from the source tree being packed, never from the produced packages: reading
lib/ folders back out of a nupkg would let a package that lost a framework define its own expectation.

* source_frameworks(root): the product default TargetFrameworks of a source checkout (core, extensions and studio
  src/Directory.Build.props must agree).
* manifest_frameworks(manifest): the same list for scripts that only hold a package inventory, read from the props
  at the manifest's source_commit (source_frameworks_at); every manifest row is then checked against it.

* expected_package_frameworks(package_id, actual, product): every packed package is expected to target the product
  set. A package may differ only through FRAMEWORK_EXCEPTIONS below; any other difference fails closed, so a csproj
  that narrows its TargetFrameworks cannot lower its own expectation.
"""

from __future__ import annotations

from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET

PRODUCT_PROPS = (
    "core/src/Directory.Build.props",
    "extensions/src/Directory.Build.props",
    "studio/src/Directory.Build.props",
)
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
# Keyed by the product set as a frozenset, so the order TargetFrameworks lists them in does not matter.
FRAMEWORK_EXCEPTIONS: dict[frozenset[str], dict[str, tuple[str, ...]]] = {
    # release/3.10.0, release/3.11.0 and main before the net8 drop: the core MySQL providers skip net10.0.
    frozenset({"net8.0", "net9.0", "net10.0"}): {package: ("net8.0", "net9.0") for package in _MYSQL_CORE},
    # After the net8 drop: all seven MySQL providers ship net9.0 only and must carry the net10.0 guard below.
    frozenset({"net9.0", "net10.0"}): {package: ("net9.0",) for package in _MYSQL_CORE + _MYSQL_EXTENSIONS},
}
# Product sets on which listed packages must ship the net10.0 guard (MySqlNet10Guard.targets) instead of lib/net10.0.
# 3.10/3.11 (net8;net9;net10) predate the guard, so their core MySQL providers ship neither.
GUARDED_PRODUCTS = {frozenset({"net9.0", "net10.0"})}
GUARD_ASSET = "buildTransitive/net10.0/{package}.targets"


def _checked(frameworks: list[str], origin: str) -> tuple[str, ...]:
    if not frameworks or not all(TFM.fullmatch(item) for item in frameworks) or len(set(frameworks)) != len(frameworks):
        raise ValueError(f"{origin} does not list a clean set of net<major>.<minor> target frameworks: {frameworks}")
    return tuple(frameworks)


def _props_text_frameworks(data: bytes, origin: str) -> tuple[str, ...]:
    root = ET.fromstring(data)
    parents = {child: parent for parent in root.iter() for child in parent}
    elements = [element for element in root.iter() if element.tag == "TargetFrameworks"]
    if len(elements) != 1:
        raise ValueError(f"{origin} must declare TargetFrameworks exactly once")
    if "Condition" in elements[0].attrib or "Condition" in parents.get(elements[0], root).attrib:
        raise ValueError(f"{origin} must declare TargetFrameworks unconditionally")
    return _checked([item.strip() for item in (elements[0].text or "").split(";") if item.strip()], origin)


def props_frameworks(path: Path) -> tuple[str, ...]:
    """TargetFrameworks declared by one Directory.Build.props."""
    return _props_text_frameworks(path.read_bytes(), str(path))


def source_frameworks(root: Path) -> tuple[str, ...]:
    """The product default TargetFrameworks of the source checkout at root."""
    found = {relative: props_frameworks(root / relative) for relative in PRODUCT_PROPS}
    if len(set(found.values())) != 1:
        raise ValueError(f"Product Directory.Build.props disagree on TargetFrameworks: {found}")
    return next(iter(found.values()))


def source_frameworks_at(commit: str, repository: Path) -> tuple[str, ...]:
    """source_frameworks for a commit, read with git show from the product props at that commit.

    repository must be the proven source checkout (the one whose HEAD was checked against commit), not the tooling
    checkout this script runs from, which may be shallow."""
    if not re.fullmatch(r"[0-9a-f]{40}", commit or ""):
        raise ValueError(f"Source commit must be a full SHA: {commit!r}")
    found = {}
    for relative in PRODUCT_PROPS:
        result = subprocess.run(["git", "-C", str(repository), "show", f"{commit}:{relative}"], capture_output=True)
        if result.returncode:
            raise ValueError(f"Cannot read {relative} at source commit {commit}")
        found[relative] = _props_text_frameworks(result.stdout, f"{relative}@{commit}")
    if len(set(found.values())) != 1:
        raise ValueError(f"Product Directory.Build.props disagree on TargetFrameworks at {commit}: {found}")
    return next(iter(found.values()))


def manifest_frameworks(manifest: dict, source_root: Path | None = None, pinned: tuple[str, ...] | None = None) -> tuple[str, ...]:
    """The product default TargetFrameworks for a package inventory, from the props at its source_commit.

    The Elsa row does not define the default; like every other row it is checked against it. Immutable historical
    evidence whose source predates the product layout passes its reviewed, pinned list instead."""
    if pinned is not None:
        return _checked(list(pinned), "Pinned historical frameworks")
    if source_root is None:
        raise ValueError("Product frameworks need the proven source checkout that holds the manifest source_commit")
    product = source_frameworks_at(manifest.get("source_commit", ""), source_root)
    for row in manifest.get("packages", []):
        expected_package_frameworks(row.get("id", ""), list(row.get("frameworks", [])), product)
    return product


def expected_package_frameworks(package_id: str, actual: list[str] | tuple[str, ...],
                                product: tuple[str, ...]) -> tuple[str, ...]:
    """The frameworks package_id must target: the product set, or its reviewed exception. Fails closed otherwise."""
    expected = FRAMEWORK_EXCEPTIONS.get(frozenset(product), {}).get(package_id, tuple(product))
    if set(actual) != set(expected) or len(set(actual)) != len(actual):
        raise ValueError(f"Package {package_id} targets {list(actual)} but the expected set is {list(expected)} "
                         f"(product {list(product)}); deviations need a reviewed entry in source_frameworks.FRAMEWORK_EXCEPTIONS")
    return expected


def required_guard_assets(package_id: str, product: tuple[str, ...]) -> set[str]:
    """The net10.0 guard a listed package must ship on a guarded product set (net9;net10); empty otherwise."""
    product_key = frozenset(product)
    if product_key not in GUARDED_PRODUCTS or package_id not in FRAMEWORK_EXCEPTIONS.get(product_key, {}):
        return set()
    return {GUARD_ASSET.format(package=package_id)}
