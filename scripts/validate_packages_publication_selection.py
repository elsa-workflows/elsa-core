#!/usr/bin/env python3
"""Reject a manual Packages run whose publication inputs do not fit the dispatched ref.

The validate_publication_selection job in .github/workflows/packages.yml runs this before the package
build and every publisher. The ref and inputs arrive as environment variables, never as script text:

    REF                    github.ref, e.g. refs/heads/main or refs/tags/3.10.0
    PUBLISH_PREVIEW_FEEDZ  inputs.publish_preview_feedz ("true" or "false")
    PUBLISH_NUGET          inputs.publish_nuget
    PUBLISH_NPM            inputs.publish_npm
    DEPLOY_COVERAGE        inputs.deploy_coverage
    EXCLUDE_IDS            inputs.exclude_ids (optional; empty means none)
    PROMOTE_CANDIDATE_VERSION
                           inputs.promote_candidate_version (optional; empty means not a candidate promotion)
    PROMOTE_TARGET         inputs.promote_target (all, feedz or nuget; anything else fails closed; only
                           all is accepted without a promote_candidate_version). nuget is always rejected:
                           nuget.org publishes from a GitHub Release, not from dispatch. all and feedz
                           publish Feedz only.
    VERIFY_RELEASE_EVIDENCE_VERSION
                           inputs.verify_release_evidence_version (optional; empty means not a
                           release-evidence re-verify)
"""

from __future__ import annotations

import json
import os
import re
import sys
from pathlib import Path

from validate_packages_id_set import STABLE_310_PATTERN, is_stable_310, parse_exclude_ids

# Release tags carry no "v" prefix: 3.8.4, 3.8.0-rc2, 3.8.0-preview1.
RELEASE_TAG = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?")
# Python source of the 3.10 patch is STABLE_310_PATTERN; this only adds the optional prerelease suffix.
CANONICAL_310 = re.compile(STABLE_310_PATTERN + r"(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?")
# Only these branches upload a Pages artifact that deploy_coverage can deploy.
COVERAGE_REFS = ("refs/heads/main", "refs/heads/release/3.6.1")
PROMOTE_REF = "refs/heads/main"
PROMOTE_VERSION = re.compile(r"3\.(?:10|11)\.(?:0|[1-9][0-9]*)")
PROMOTE_TARGETS = ("all", "feedz", "nuget")
PIN_FILE = Path(__file__).resolve().parents[1] / ".github/release-pins/consolidated.json"


def legacy_release_pin_versions(pin_file: Path = PIN_FILE) -> set[str]:
    """Versions recovered from an original release artifact, pinned with legacy_release_artifact."""
    try:
        document = json.loads(pin_file.read_text(encoding="utf-8"))
    except FileNotFoundError:
        raise SystemExit(f"Release pin file {pin_file} is missing.")
    except (OSError, json.JSONDecodeError) as error:
        raise SystemExit(f"Release pin file {pin_file} is unreadable: {error}") from None
    if not isinstance(document, dict):
        raise SystemExit(f"Release pin file {pin_file} must be an object keyed by version.")
    return {
        version for version, entry in document.items()
        if isinstance(entry, dict) and entry.get("legacy_release_artifact") is True
    }


def is_allowed_promote_version(version: str) -> bool:
    return bool(PROMOTE_VERSION.fullmatch(version)) or version in legacy_release_pin_versions()


def release_version(tag: str) -> str:
    """Canonical major.minor.patch for a release tag, stripping leading zeros and any prerelease suffix."""
    core = tag.split("-")[0]
    return ".".join(str(int(part)) for part in core.split("."))


def selection_errors(
    ref: str,
    *,
    feedz: bool = False,
    nuget: bool = False,
    npm: bool = False,
    coverage: bool = False,
    exclude_ids: str | None = None,
    promote: str | None = None,
    target: str = "all",
    verify: str | None = None,
) -> list[str]:
    """Return why this selection must not run; an empty list means it may."""
    errors = []
    promote = (promote or "").strip()
    verify = (verify or "").strip()
    if target not in PROMOTE_TARGETS:
        # Fails closed on any unknown value, before any promotion or other publication is considered.
        return [f"promote_target {target!r} must be one of {', '.join(PROMOTE_TARGETS)}."]
    if target != "all" and not promote and not verify:
        return [f"promote_target {target!r} is only accepted together with promote_candidate_version."]
    if nuget:
        errors.append("nuget.org publication requires a published GitHub Release, not a publish_nuget dispatch.")
    if verify:
        if ref != PROMOTE_REF:
            errors.append(f"Release evidence re-verify requires {PROMOTE_REF}.")
        if not PROMOTE_VERSION.fullmatch(verify):
            errors.append(f"verify_release_evidence_version {verify!r} is not a version such as 3.10.3.")
        if promote:
            errors.append("verify_release_evidence_version cannot be combined with promote_candidate_version.")
        if target != "all":
            errors.append("verify_release_evidence_version cannot be combined with a promote_target other than all.")
        for selected, name in ((feedz, "publish_preview_feedz"), (nuget, "publish_nuget"), (npm, "publish_npm"),
                               (coverage, "deploy_coverage"), (parse_exclude_ids(exclude_ids), "exclude_ids")):
            if selected:
                errors.append(f"verify_release_evidence_version cannot be combined with {name}.")
        return errors
    if promote:
        # Candidate promotion is Feedz-only from dispatch: main only, a version, and none of the other
        # publication switches. nuget.org publishes when the matching GitHub Release is published.
        if ref != PROMOTE_REF:
            errors.append(f"Candidate promotion requires {PROMOTE_REF}.")
        if not is_allowed_promote_version(promote):
            errors.append(f"promote_candidate_version {promote!r} is not a version such as 3.10.1.")
        if target == "nuget":
            errors.append("nuget.org publication requires a published GitHub Release, not promote_target nuget.")
        for selected, name in ((feedz, "publish_preview_feedz"), (nuget, "publish_nuget"), (npm, "publish_npm"),
                               (coverage, "deploy_coverage"), (parse_exclude_ids(exclude_ids), "exclude_ids")):
            if selected:
                errors.append(f"promote_candidate_version cannot be combined with {name}.")
        return errors
    if ref.startswith("refs/heads/"):
        if npm:
            errors.append("Studio npm publication requires a release tag ref, not a branch.")
    elif ref.startswith("refs/tags/"):
        tag = ref[len("refs/tags/"):]
        if not RELEASE_TAG.fullmatch(tag):
            return [*errors, f"Tag {tag!r} is not a release version such as 3.8.4 or 3.8.0-rc2."]
        # 3.10.x prerelease tags may still publish to Feedz at the tag version.
        # Stable 3.10.x Feedz is owned only by the candidate promotion mode of packages.yml.
        # nuget.org is not a dispatch target; it publishes from the GitHub Release.
        major, minor = (int(part) for part in tag.split(".")[:2])
        published = release_version(tag)
        legacy_pins = legacy_release_pin_versions()
        if npm and published in legacy_pins:
            errors.append("This version does not publish Studio npm packages.")
        feedz_from_tag = (major, minor) == (3, 10)
        if feedz_from_tag and not tag.startswith("3.10."):
            # NuGet would normalize 03.10.0 to 3.10.0, and the Feedz job matches the literal 3.10. prefix.
            return [*errors, f"Tag {tag!r} names a 3.10 release without the canonical 3.10. prefix."]
        if feedz_from_tag and not CANONICAL_310.fullmatch(tag):
            return [*errors, f"Tag {tag!r} names a 3.10 release without a canonical patch number."]
        if feedz and is_stable_310(tag):
            errors.append("Feedz publication for stable 3.10.x is owned by the candidate promotion mode of packages.yml (promote_candidate_version).")
        elif feedz and not feedz_from_tag:
            errors.append("Feedz publication from a tag is limited to 3.10.x prerelease tags; publish previews from a branch.")
        if npm and is_stable_310(tag):
            errors.append("Studio npm publication for stable 3.10.x stays fail-closed until the 231-ID nuget.org promote guard can pass.")
    else:
        return [*errors, f"Ref {ref!r} is neither a branch nor a tag."]
    if coverage and ref not in COVERAGE_REFS:
        errors.append(f"Coverage deployment requires {' or '.join(COVERAGE_REFS)}.")
    if parse_exclude_ids(exclude_ids):
        errors.append("exclude_ids is not accepted on workflow_dispatch; nuget.org exclusions come from the reviewed pin.")
    return errors


def _flag(name: str) -> bool:
    value = os.environ.get(name, "")
    if value not in ("true", "false"):
        raise SystemExit(f"{name} must be 'true' or 'false', got {value!r}.")
    return value == "true"


def main() -> int:
    ref = os.environ.get("REF", "")
    errors = selection_errors(
        ref,
        feedz=_flag("PUBLISH_PREVIEW_FEEDZ"),
        nuget=_flag("PUBLISH_NUGET"),
        npm=_flag("PUBLISH_NPM"),
        coverage=_flag("DEPLOY_COVERAGE"),
        exclude_ids=os.environ.get("EXCLUDE_IDS"),
        promote=os.environ.get("PROMOTE_CANDIDATE_VERSION", ""),
        target=os.environ.get("PROMOTE_TARGET", "all"),
        verify=os.environ.get("VERIFY_RELEASE_EVIDENCE_VERSION", ""),
    )
    for error in errors:
        print(error, file=sys.stderr)
    if errors:
        return 1
    print(f"Publication selection accepted for {ref}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
