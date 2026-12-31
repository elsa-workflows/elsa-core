#!/usr/bin/env python3
"""Fetch and verify a pinned, unpublished consolidated candidate before any feed upload. Never publishes.

The pin for each version lives in .github/release-pins/consolidated.json (data only, one entry per version).
Every command takes --version and fails closed on an unknown version or a missing/malformed pin field.

    validate-pin --version V  check the pin entry only (no network, no download).
    retrieve --version V --output DIR
                              (needs GH_TOKEN) fetch run/artifact/compare metadata and the artifact zip into
                              DIR, then run every check below so a bad input fails early.
    verify --version V --transport DIR [--stage DIR]
                              (refuses to run with a GitHub token in the environment) re-run every check on
                              the files in DIR and, with --stage, extract the sealed .nupkg/.snupkg files.
    pin-output --version V --feed feedz|nuget
                              print exclude_ids and the expected package count as step outputs.
    count --version V --feed feedz|nuget --dir DIR
                              fail unless DIR holds exactly the pinned number of .nupkg files.
    evidence-eligible --version V
                              print true if the pin has an index attestation, otherwise false.
    require-published-release --version V
                              fail closed unless a published, non-draft, non-prerelease GitHub Release
                              exists for V, the tag commit equals the pin source_sha, and Elsa V is on
                              Feedz. Uses GH_TOKEN (the run token) for GitHub API reads and public HTTP
                              for Feedz. Run this before the nuget-org environment.

Every check raises SystemExit with a reason; a failed check means nothing may be pushed.
"""

from __future__ import annotations

import argparse
import io
import hashlib
import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.request
import zipfile
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import Path, PurePosixPath

from release_trains import candidate_version_pattern

TOKEN_NAMES = ("GH_TOKEN", "GITHUB_TOKEN", "ACTIONS_READ_TOKEN")
SEAL_NAME = "preupload-manifest.json"
PACKAGE_FILE = re.compile(r"(?P<id>.+)\.(?P<version>[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?)\.(?P<kind>nupkg|snupkg)")
TRANSPORT_FILES = ("candidate.zip", "run.json", "artifact.json", "compare.json")
REPOSITORY = "elsa-workflows/elsa-core"
PIN_FILE = Path(__file__).resolve().parents[1] / ".github/release-pins/consolidated.json"
GITHUB_API = "https://api.github.com"
FEEDZ_ELSA_NUPKG = "https://f.feedz.io/elsa-workflows/elsa-3/nuget/v3/packages/elsa/{version}/elsa.{version}.nupkg"
HTTP_USER_AGENT = "elsa-core-packages-gate"

# The staged 3.10.0 candidate must never be promoted. These stay hard-coded here, not in the pin file.
FORBIDDEN_RUNS = {40347931480}
FORBIDDEN_ARTIFACTS = {12664519771}
FORBIDDEN_SOURCES = {"5cff67228e550b353b3483eb3b37dfdb73a41c74"}
# Workflow files a candidate run may have been produced by. The 3.10.1 candidate (run 43236516383) was produced
# by the per-version workflow that has since been folded into prepare-consolidated-release-candidate.yml; a
# run records the path it ran from, so both are accepted.
PRODUCER_WORKFLOWS = {
    ".github/workflows/prepare-consolidated-release-candidate.yml",
    ".github/workflows/prepare-consolidated-3.10.1-release-candidate.yml",
}
PIN_FIELDS = ("run_id", "artifact_id", "source_sha", "archive_sha256", "manifest_sha256",
              "feedz_count", "nuget_count", "exclude_ids", "ancestry_branch")
VERSION_KEY = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+")
CANDIDATE_VERSION_KEY = candidate_version_pattern()
# Release tags carry no "v" prefix: 3.8.4, 3.8.0-rc2, 3.8.0-preview1.
RELEASE_TAG = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?")
HEX40 = re.compile(r"[0-9a-f]{40}")
HEX64 = re.compile(r"[0-9a-f]{64}")
PACKAGE_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
# The only package a 3.11.x pin may hold back, and only from nuget.org. Feedz always gets the full inventory.
NUGET_ONLY_EXCLUSION_311 = "Elsa.Platform.Integration"
BRANCH = re.compile(r"[A-Za-z0-9][A-Za-z0-9._/-]*")


def require(condition: bool, message: str) -> None:
    if not condition:
        raise SystemExit(message)


def sha256_file(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


LEGACY_PIN_FIELDS = ("run_id", "artifact_id", "source_sha", "archive_sha256",
                     "feedz_count", "nuget_count", "exclude_ids", "ancestry_branch",
                     "legacy_release_artifact")
LEGACY_DISPATCH_PIN_FIELDS = (*LEGACY_PIN_FIELDS, "manifest_sha256")
LEGACY_RELEASE_WORKFLOW = ".github/workflows/packages.yml"
LEGACY_RELEASE_ARTIFACT_NAME = "elsa-nuget-packages"
REPOSITORY_URL = f"https://github.com/{REPOSITORY}"


@dataclass(frozen=True)
class Pin:
    version: str
    run_id: int
    artifact_id: int
    source_sha: str
    archive_sha256: str
    manifest_sha256: str
    feedz_count: int
    nuget_count: int
    exclude_ids: tuple[str, ...]
    ancestry_branch: str
    tooling_sha: str | None = None
    legacy_release_artifact: bool = False
    predates_index_attestation: bool = False

    @property
    def legacy_dispatch_candidate(self) -> bool:
        return self.legacy_release_artifact and is_legacy_dispatch_version(self.version)

    @property
    def artifact_name(self) -> str:
        if self.legacy_dispatch_candidate:
            return f"core-candidate-{self.source_sha}-{self.run_id}-1"
        if self.legacy_release_artifact:
            return LEGACY_RELEASE_ARTIFACT_NAME
        return f"consolidated-candidate-{self.source_sha}-{self.run_id}-1"


def _is_positive_int(value: object) -> bool:
    return isinstance(value, int) and not isinstance(value, bool) and value > 0



def predates_sealed_candidates(version: str) -> bool:
    """True for trains that predate sealed candidates, i.e. below 3.10."""
    core = version.split("-")[0]
    try:
        major, minor, *_ = (int(part) for part in core.split("."))
    except ValueError:
        return False
    return (major, minor) < (3, 10)


def is_legacy_dispatch_version(version: str) -> bool:
    """True for legacy 3.7.x/3.8.x/3.9.x lines whose packages.yml seals core-candidate via workflow_dispatch."""
    core = version.split("-")[0]
    try:
        major, minor, *_ = (int(part) for part in core.split("."))
    except ValueError:
        return False
    return (3, 7) <= (major, minor) <= (3, 9)


def validate_pin_entry(version: str, entry: object) -> Pin:
    """Check one pin entry field by field and return it; every problem is a SystemExit naming the field."""
    require(isinstance(entry, dict), f"Pin entry for {version} must be an object.")
    legacy = entry.get("legacy_release_artifact") is True
    legacy_dispatch = legacy and is_legacy_dispatch_version(version)
    if legacy:
        require(predates_sealed_candidates(version),
                f"Pin {version} cannot use legacy_release_artifact; 3.10 and later require a sealed candidate.")
    if version.startswith(("3.11.", "3.12.")):
        fields = (*PIN_FIELDS, "tooling_sha")
    elif legacy_dispatch:
        fields = LEGACY_DISPATCH_PIN_FIELDS
    elif legacy:
        fields = LEGACY_PIN_FIELDS
    else:
        fields = PIN_FIELDS
    missing = [field for field in fields if field not in entry]
    require(not missing, f"Pin entry for {version} is missing: {', '.join(missing)}.")
    allowed = set(fields)
    if isinstance(entry, dict) and "legacy_release_artifact" in entry:
        require(isinstance(entry["legacy_release_artifact"], bool),
                f"Pin {version}.legacy_release_artifact must be a boolean.")
        allowed.add("legacy_release_artifact")
    if isinstance(entry, dict) and "predates_index_attestation" in entry:
        require(isinstance(entry["predates_index_attestation"], bool),
                f"Pin {version}.predates_index_attestation must be a boolean.")
        require(not legacy,
                f"Pin {version} cannot set predates_index_attestation on a legacy_release_artifact pin.")
        allowed.add("predates_index_attestation")
    unknown = sorted(set(entry) - allowed)
    require(not unknown, f"Pin entry for {version} has unknown fields: {', '.join(unknown)}.")
    for field in ("run_id", "artifact_id", "feedz_count", "nuget_count"):
        require(_is_positive_int(entry[field]), f"Pin {version}.{field} must be a positive integer.")
    require(isinstance(entry["source_sha"], str) and HEX40.fullmatch(entry["source_sha"]),
            f"Pin {version}.source_sha must be 40 lowercase hex characters.")
    digest_fields = ("archive_sha256",) if (legacy and not legacy_dispatch) else ("archive_sha256", "manifest_sha256")
    for field in digest_fields:
        require(isinstance(entry[field], str) and HEX64.fullmatch(entry[field]),
                f"Pin {version}.{field} must be 64 lowercase hex characters.")
    if legacy:
        require(entry.get("legacy_release_artifact") is True, f"Pin {version}.legacy_release_artifact must be true.")
    exclude = entry["exclude_ids"]
    require(isinstance(exclude, list) and all(isinstance(item, str) and PACKAGE_ID.fullmatch(item) for item in exclude)
            and len(set(exclude)) == len(exclude),
            f"Pin {version}.exclude_ids must be a list of distinct package ID strings.")
    require(isinstance(entry["ancestry_branch"], str) and BRANCH.fullmatch(entry["ancestry_branch"])
            and ".." not in entry["ancestry_branch"],
            f"Pin {version}.ancestry_branch must be a branch name.")
    if version.startswith("3.11."):
        from validate_packages_id_set import STABLE_311, expected_ids_file, load_expected_ids
        require(STABLE_311.fullmatch(version), f"Pin version {version} must be a canonical stable 3.11 version.")
        require(entry["ancestry_branch"] == "release/3.11.0",
                f"Pin {version} must name the release/3.11.0 source line.")
        require(isinstance(entry["tooling_sha"], str) and HEX40.fullmatch(entry["tooling_sha"]),
                f"Pin {version}.tooling_sha must be 40 lowercase hex characters.")
        expected = load_expected_ids(expected_ids_file(version))
        require(entry["feedz_count"] == len(expected),
                f"Pin {version} must use the full reviewed 3.11 inventory on Feedz.")
        require(exclude in ([], [NUGET_ONLY_EXCLUSION_311]) and (not exclude or NUGET_ONLY_EXCLUSION_311 in expected),
                f"Pin {version} may exclude only {NUGET_ONLY_EXCLUSION_311}, from nuget.org, and it must be in the reviewed inventory.")
    if version.startswith("3.12."):
        from release_trains import train_rules
        from validate_packages_id_set import expected_ids_file, load_expected_ids
        require(train_rules(version) is not None,
                f"Pin version {version} must be a canonical stable or preview 3.12 version.")
        require(entry["ancestry_branch"] == "release/3.12.0",
                f"Pin {version} must name the release/3.12.0 source line.")
        require(isinstance(entry["tooling_sha"], str) and HEX40.fullmatch(entry["tooling_sha"]),
                f"Pin {version}.tooling_sha must be 40 lowercase hex characters.")
        expected = load_expected_ids(expected_ids_file(version))
        require(entry["feedz_count"] == len(expected),
                f"Pin {version} must use the full reviewed 3.12 inventory on Feedz.")
        require(exclude in ([], [NUGET_ONLY_EXCLUSION_311]) and (not exclude or NUGET_ONLY_EXCLUSION_311 in expected),
                f"Pin {version} may exclude only {NUGET_ONLY_EXCLUSION_311}, from nuget.org, and it must be in the reviewed inventory.")
    if legacy:
        from validate_packages_id_set import expected_ids_file, load_expected_ids
        expected = load_expected_ids(expected_ids_file(version))
        require(entry["feedz_count"] == len(expected) and entry["nuget_count"] == len(expected) and not exclude,
                f"Pin {version} must use the reviewed legacy release inventory on both feeds, with no exclusions.")
    require(entry["nuget_count"] == entry["feedz_count"] - len(exclude),
            f"Pin {version}.nuget_count must be feedz_count minus the number of exclude_ids.")
    require(entry["run_id"] not in FORBIDDEN_RUNS and entry["artifact_id"] not in FORBIDDEN_ARTIFACTS
            and entry["source_sha"] not in FORBIDDEN_SOURCES,
            f"Pin {version} names the staged 3.10.0 candidate, which must never be promoted.")
    return Pin(version=version, run_id=entry["run_id"], artifact_id=entry["artifact_id"], source_sha=entry["source_sha"],
               archive_sha256=entry["archive_sha256"], manifest_sha256="" if (legacy and not legacy_dispatch) else entry["manifest_sha256"],
               feedz_count=entry["feedz_count"], nuget_count=entry["nuget_count"],
               exclude_ids=tuple(exclude), ancestry_branch=entry["ancestry_branch"], tooling_sha=entry.get("tooling_sha"),
               legacy_release_artifact=legacy,
               predates_index_attestation=entry.get("predates_index_attestation") is True)


def is_version_key(version: object) -> bool:
    """Accept legacy stable pins and previews explicitly enabled by the release-train policy."""
    return isinstance(version, str) and bool(VERSION_KEY.fullmatch(version) or CANDIDATE_VERSION_KEY.fullmatch(version))


def load_pin_document(pin_file: Path = PIN_FILE) -> dict:
    try:
        document = json.loads(pin_file.read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise SystemExit(f"Pin file {pin_file} is unreadable: {error}") from None
    require(isinstance(document, dict) and all(is_version_key(key) for key in document),
            "Pin file must be an object keyed only by version.")
    return document


def load_pin(version: str, pin_file: Path = PIN_FILE) -> Pin:
    require(is_version_key(version), f"{version!r} is not a version such as 3.10.1.")
    document = load_pin_document(pin_file)
    require(version in document, f"No candidate pin for version {version}; add a reviewed entry to {pin_file.name}.")
    return validate_pin_entry(version, document[version])


def github_json(path: str) -> dict:
    """GET a GitHub API path. Uses GH_TOKEN or GITHUB_TOKEN when set.

    require_published_release passes github.token. That job has contents: read and no
    nuget-org environment, so the token does not wait on nuget-org approval.
    """
    url = f"{GITHUB_API}/{path.lstrip('/')}"
    headers = {
        "Accept": "application/vnd.github+json",
        "User-Agent": HTTP_USER_AGENT,
        "X-GitHub-Api-Version": "2022-11-28",
    }
    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
    if token:
        headers["Authorization"] = f"Bearer {token}"
    request = urllib.request.Request(url, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            payload = json.loads(response.read())
    except urllib.error.HTTPError as error:
        if error.code == 404:
            raise SystemExit(f"GitHub API {path} was not found.") from None
        raise SystemExit(f"GitHub API {path} failed: HTTP {error.code}.") from None
    except urllib.error.URLError as error:
        raise SystemExit(f"GitHub API {path} failed: {error}.") from None
    require(isinstance(payload, dict), f"GitHub API {path} did not return an object.")
    return payload


def feedz_has_version(version: str) -> bool:
    """True when the Elsa nupkg for this version is on Feedz. HEAD first; GET with Range if HEAD is refused.

    A missing package returns False. A network or Feedz service failure raises SystemExit so
    require_published_release stays closed without reporting the version as unpublished.
    """
    url = FEEDZ_ELSA_NUPKG.format(version=version)
    for method, extra in (("HEAD", {}), ("GET", {"Range": "bytes=0-0"})):
        headers = {"User-Agent": HTTP_USER_AGENT, **extra}
        request = urllib.request.Request(url, method=method, headers=headers)
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                return 200 <= getattr(response, "status", 200) < 300
        except urllib.error.HTTPError as error:
            if error.code == 405 and method == "HEAD":
                continue
            if error.code == 404:
                return False
            raise SystemExit(f"Feedz is unreachable for {version}: HTTP {error.code}. Retry the nuget.org dispatch.") from None
        except (urllib.error.URLError, TimeoutError) as error:
            raise SystemExit(f"Feedz is unreachable for {version}: {error}. Retry the nuget.org dispatch.") from None
    return False


def require_published_release(version: str, pin_file: Path = PIN_FILE) -> str:
    """Fail closed unless nuget.org may publish this pinned version from a main dispatch.

    A published, non-draft, non-prerelease GitHub Release must already exist for VERSION, its tag
    commit must equal the pin source_sha, and Elsa VERSION must already be on Feedz.
    """
    pin = load_pin(version, pin_file)
    try:
        release = github_json(f"repos/{REPOSITORY}/releases/tags/{version}")
    except SystemExit as error:
        message = str(error)
        if "was not found" in message:
            raise SystemExit(
                f"nuget.org publication for {version} requires a published, non-draft GitHub Release "
                f"for that tag. Drafts are not visible at this API. Create the GitHub Release first."
            ) from None
        raise
    require(release.get("tag_name") == version, f"GitHub Release tag_name {release.get('tag_name')!r} is not {version}.")
    require(release.get("draft") is not True, f"GitHub Release {version} is a draft; publish it first.")
    require(release.get("prerelease") is not True,
            f"nuget.org publication for {version} requires a stable GitHub Release, not a prerelease.")
    try:
        commit = github_json(f"repos/{REPOSITORY}/commits/refs/tags/{version}")
    except SystemExit as error:
        if "was not found" in str(error):
            raise SystemExit(f"Tag {version} has no commit.") from None
        raise
    tag_sha = commit.get("sha")
    require(isinstance(tag_sha, str) and HEX40.fullmatch(tag_sha), f"Tag {version} did not resolve to a commit SHA.")
    require(tag_sha == pin.source_sha,
            f"Tag {version} commit {tag_sha} is not the pin source_sha {pin.source_sha}.")
    require(feedz_has_version(version),
            f"{version} is not on Feedz; publish Feedz QA first, then dispatch nuget.org.")
    return f"version={version}\ntag_sha={tag_sha}\n"


def check_run_id(pin: Pin, run_id: int) -> None:
    require(run_id not in FORBIDDEN_RUNS,
            f"Run {run_id} is the staged 3.10.0 candidate run and must never be promoted.")
    require(run_id == pin.run_id, f"Run {run_id} is not the pinned {pin.version} candidate run {pin.run_id}.")


def check_artifact_id(pin: Pin, artifact_id: int) -> None:
    require(artifact_id not in FORBIDDEN_ARTIFACTS,
            f"Artifact {artifact_id} is the staged 3.10.0 candidate artifact and must never be promoted.")
    require(artifact_id == pin.artifact_id,
            f"Artifact {artifact_id} is not the pinned {pin.version} candidate artifact {pin.artifact_id}.")


def check_source(pin: Pin, commit: str, where: str) -> None:
    require(commit not in FORBIDDEN_SOURCES, f"{where} names the 3.10.0 source commit {commit}.")
    require(commit == pin.source_sha, f"{where} {commit!r} is not the pinned source {pin.source_sha}.")


def check_run_head(pin: Pin, head_sha: object, head_branch: object, where: str) -> None:
    """The commit a producer run executed.

    Dispatched from the release branch (3.10.1), that commit is the source itself. Dispatched from main (every later
    version), it is main's tooling commit, and the source is attested by the artifact name, the sealed manifest and the
    ancestry check instead.
    """
    require(head_sha not in FORBIDDEN_SOURCES, f"{where} names the 3.10.0 source commit {head_sha}.")
    if pin.legacy_release_artifact:
        require(head_sha == pin.source_sha, f"{where} {head_sha!r} is not the pinned source {pin.source_sha}.")
        return
    if pin.tooling_sha is not None:
        require(head_branch == "main" and head_sha == pin.tooling_sha,
                f"{where} does not match the pinned main tooling commit.")
        return
    require(head_sha == pin.source_sha or (head_branch == "main" and isinstance(head_sha, str) and HEX40.fullmatch(head_sha)),
            f"{where} {head_sha!r} is neither the pinned source {pin.source_sha} nor a commit run from main.")


def check_run(pin: Pin, run: dict) -> None:
    check_run_id(pin, run.get("id"))
    require(run.get("run_attempt") == 1, "Candidate run attempt is not attempt 1.")
    check_run_head(pin, run.get("head_sha"), run.get("head_branch"), "Candidate run head_sha")
    if pin.legacy_dispatch_candidate:
        require(run.get("status") == "completed" and run.get("conclusion") == "success",
                "Legacy candidate run did not succeed.")
        require(run.get("event") == "workflow_dispatch" and run.get("path") == LEGACY_RELEASE_WORKFLOW,
                "Legacy candidate run was not produced by a packages.yml workflow_dispatch event.")
        return
    if pin.legacy_release_artifact:
        require(run.get("status") == "completed" and run.get("conclusion") in {"success", "failure"},
                "Legacy release run is not a completed attempt.")
        require(run.get("event") == "release" and run.get("path") == LEGACY_RELEASE_WORKFLOW,
                "Legacy release run was not produced by a packages.yml release event.")
        return
    require(run.get("conclusion") == "success" and run.get("status") == "completed", "Candidate run did not succeed.")
    producer_paths = {".github/workflows/prepare-consolidated-release-candidate.yml"} if pin.tooling_sha else PRODUCER_WORKFLOWS
    require(run.get("event") == "workflow_dispatch" and run.get("path") in producer_paths,
            "Candidate run was not produced by a consolidated candidate workflow.")


def check_artifact(pin: Pin, artifact: dict) -> None:
    check_artifact_id(pin, artifact.get("id"))
    require(artifact.get("name") == pin.artifact_name, "Candidate artifact name mismatch.")
    require(artifact.get("expired") is False, "Candidate artifact has expired.")
    require(artifact.get("digest") == f"sha256:{pin.archive_sha256}", "Candidate artifact digest does not match the pin.")
    workflow_run = artifact.get("workflow_run") or {}
    check_run_id(pin, workflow_run.get("id"))
    check_run_head(pin, workflow_run.get("head_sha"), workflow_run.get("head_branch"), "Candidate artifact workflow_run.head_sha")


def check_ancestry(pin: Pin, compare: dict) -> None:
    """compare is GET compare/<ancestry_branch>...<source>; 'behind' or 'identical' means source is on the branch."""
    require(compare.get("status") in ("behind", "identical"),
            f"Source {pin.source_sha} is not an ancestor of {pin.ancestry_branch} (compare status {compare.get('status')!r}).")
    require((compare.get("merge_base_commit") or {}).get("sha") == pin.source_sha,
            "Compare merge base is not the pinned source commit.")


def check_archive(pin: Pin, archive: Path) -> None:
    require(archive.is_file() and not archive.is_symlink(), "Candidate archive missing.")
    require(sha256_file(archive) == pin.archive_sha256, "Candidate archive sha256 does not match the pin.")


def read_manifest(pin: Pin, archive: Path) -> dict:
    with zipfile.ZipFile(archive) as zipped:
        require(SEAL_NAME in zipped.namelist(), "Candidate seal missing.")
        data = zipped.read(SEAL_NAME)
    require(hashlib.sha256(data).hexdigest() == pin.manifest_sha256, "Candidate manifest sha256 does not match the pin.")
    manifest = json.loads(data)
    require(manifest.get("schema") == 1 and manifest.get("published") is False and manifest.get("version") == pin.version
            and manifest.get("run_id") == pin.run_id and manifest.get("run_attempt") == 1,
            "Candidate manifest identity does not match the pin.")
    check_source(pin, manifest.get("source_commit"), "Candidate manifest source_commit")
    return manifest


def sealed_packages(pin: Pin, manifest: dict) -> dict[str, str]:
    """{file name: sha256} for every sealed .nupkg/.snupkg; all must be the pinned version."""
    sealed: dict[str, str] = {}
    for row in manifest.get("files") or []:
        name = PurePosixPath(row["path"]).name
        match = PACKAGE_FILE.fullmatch(name)
        if match is None or not row["path"].startswith("artifacts/"):
            continue
        require(match.group("version") == pin.version, f"Sealed package {name} is not version {pin.version}.")
        require(name not in sealed, f"Duplicate sealed package {name}.")
        sealed[name] = row["sha256"]
    nupkgs = [name for name in sealed if name.endswith(".nupkg")]
    require(len(nupkgs) == pin.feedz_count, f"Candidate seals {len(nupkgs)} .nupkg files, expected {pin.feedz_count}.")
    symbols = {name for name in sealed if name.endswith(".snupkg")}
    require(symbols == {f"{name[:-6]}.snupkg" for name in nupkgs},
            "Candidate seals unexpected or missing .snupkg pairs.")
    return sealed


def stage_packages(archive: Path, sealed: dict[str, str], output: Path) -> list[Path]:
    """Extract exactly the sealed packages, flat, checking each sha256 against the seal."""
    output.mkdir(parents=True, exist_ok=True)
    staged = []
    with zipfile.ZipFile(archive) as zipped:
        for member in zipped.infolist():
            name = PurePosixPath(member.filename).name
            if member.is_dir() or not member.filename.startswith("artifacts/") or PACKAGE_FILE.fullmatch(name) is None:
                continue
            require(".." not in PurePosixPath(member.filename).parts and name in sealed, f"Unsealed candidate entry {member.filename}.")
            destination = output / name
            require(not destination.exists(), f"Duplicate candidate package {name}.")
            digest = hashlib.sha256()
            with zipped.open(member) as reader, destination.open("xb") as writer:
                for chunk in iter(lambda: reader.read(1 << 20), b""):
                    digest.update(chunk)
                    writer.write(chunk)
            require(digest.hexdigest() == sealed[name], f"Candidate package hash mismatch: {name}.")
            staged.append(destination)
    require({path.name for path in staged} == set(sealed), "Staged packages do not match the candidate seal.")
    return staged


def stage_legacy_release_packages(pin: Pin, archive: Path, output: Path) -> list[Path]:
    """Extract a manifest-less release zip of flat .nupkg/.snupkg pairs bound to the pinned source."""
    from validate_packages_id_set import expected_ids_file, load_expected_ids

    expected = load_expected_ids(expected_ids_file(pin.version))
    output.mkdir(parents=True, exist_ok=True)
    staged: list[Path] = []
    with zipfile.ZipFile(archive) as zipped:
        entries = zipped.namelist()
        packages = [name for name in entries if name.endswith(".nupkg")]
        expected_entries = set(packages) | {f"{name[:-6]}.snupkg" for name in packages}
        require(len(packages) == pin.feedz_count and len(entries) == pin.feedz_count * 2 and set(entries) == expected_entries,
                f"Legacy release archive must contain exactly {pin.feedz_count} package and symbol pairs.")
        package_ids = []
        for name in packages:
            require(Path(name).name == name and "\\" not in name and ".." not in PurePosixPath(name).parts,
                    f"Unexpected package path in legacy release archive: {name}.")
            with zipfile.ZipFile(io.BytesIO(zipped.read(name))) as package:
                nuspecs = [path for path in package.namelist() if path.endswith(".nuspec") and "/" not in path]
                require(len(nuspecs) == 1, f"Expected one nuspec in {name}.")
                metadata = ET.fromstring(package.read(nuspecs[0])).find("{*}metadata")
                require(metadata is not None, f"Missing nuspec metadata in {name}.")
                package_id = metadata.findtext("{*}id")
                repository = metadata.find("{*}repository")
                require(
                    bool(package_id) and name == f"{package_id}.{pin.version}.nupkg"
                    and metadata.findtext("{*}version") == pin.version
                    and repository is not None
                    and repository.get("commit") == pin.source_sha
                    and repository.get("url") == REPOSITORY_URL,
                    f"Unexpected package identity or source in {name}.",
                )
                package_ids.append(package_id)
        require(len({package_id.lower() for package_id in package_ids}) == len(packages),
                "Duplicate package IDs in legacy release artifact.")
        require(sorted(package_ids) == sorted(expected),
                "Legacy release package IDs do not match the reviewed inventory.")
        for name in sorted(expected_entries):
            destination = output / Path(name).name
            require(not destination.exists(), f"Duplicate candidate package {name}.")
            with zipped.open(name) as reader, destination.open("xb") as writer:
                writer.write(reader.read())
            staged.append(destination)
    return staged


def verify_transport(pin: Pin, transport: Path, stage: Path | None = None) -> list[Path]:
    require(transport.is_dir(), "Transport directory missing.")
    for name in TRANSPORT_FILES:
        require((transport / name).is_file() and not (transport / name).is_symlink(), f"Transport file {name} missing.")
    run = json.loads((transport / "run.json").read_text())
    artifact = json.loads((transport / "artifact.json").read_text())
    check_run(pin, run)
    check_artifact(pin, artifact)
    require((artifact.get("workflow_run") or {}).get("head_sha") == run.get("head_sha"),
            "Candidate artifact and run were not produced from the same commit.")
    check_ancestry(pin, json.loads((transport / "compare.json").read_text()))
    archive = transport / "candidate.zip"
    check_archive(pin, archive)
    if pin.legacy_release_artifact and not pin.legacy_dispatch_candidate:
        return stage_legacy_release_packages(pin, archive, stage) if stage else []
    sealed = sealed_packages(pin, read_manifest(pin, archive))
    if pin.legacy_dispatch_candidate:
        from validate_packages_id_set import expected_ids_file, load_expected_ids
        expected = load_expected_ids(expected_ids_file(pin.version))
        sealed_ids = [
            PACKAGE_FILE.fullmatch(name).group("id")
            for name in sealed
            if name.endswith(".nupkg")
        ]
        require(sorted(sealed_ids) == sorted(expected),
                "Legacy candidate package IDs do not match the reviewed inventory.")
    return stage_packages(archive, sealed, stage) if stage else []


def expected_count(pin: Pin, feed: str) -> int:
    require(feed in ("feedz", "nuget"), "Feed must be feedz or nuget.")
    return pin.feedz_count if feed == "feedz" else pin.nuget_count


def count_nupkgs(directory: Path, expected: int) -> None:
    found = sorted(path.name for path in directory.glob("*.nupkg"))
    require(len(found) == expected, f"Found {len(found)} .nupkg files in {directory}, expected {expected}.")
    print(f"{len(found)} .nupkg files, as expected.")


def gh_api(endpoint: str, destination: Path) -> None:
    with destination.open("wb") as out:
        subprocess.run(["gh", "api", endpoint], check=True, stdout=out)


CANDIDATE_INDEX = "release-evidence/candidate-index.json"


def has_index_attestation(pin: Pin) -> bool:
    """False for recovered legacy releases and candidates sealed before index attestations existed."""
    return not pin.legacy_release_artifact and not pin.predates_index_attestation


def missing_candidate_index_message(pin: Pin) -> str:
    return f"Candidate {pin.version} is missing {CANDIDATE_INDEX}."


def unexpected_candidate_index_message(pin: Pin) -> str:
    return f"Candidate {pin.version} has {CANDIDATE_INDEX}; predates_index_attestation must not be set."


def require_candidate_index(archive: zipfile.ZipFile, pin: Pin) -> bytes:
    require(CANDIDATE_INDEX in archive.namelist(), missing_candidate_index_message(pin))
    return archive.read(CANDIDATE_INDEX)


def require_producer_attestation(pin: Pin, output: Path) -> None:
    if pin.legacy_release_artifact:
        return
    import tempfile
    from nuget_release_evidence import CANDIDATE, PRODUCER, verify_attestation
    run = json.loads((output / "run.json").read_bytes())
    with tempfile.TemporaryDirectory() as directory, zipfile.ZipFile(output / "candidate.zip") as archive:
        if pin.predates_index_attestation:
            require(CANDIDATE_INDEX not in archive.namelist(), unexpected_candidate_index_message(pin))
            return
        subject = Path(directory) / CANDIDATE
        subject.write_bytes(require_candidate_index(archive, pin))
        verify_attestation(subject, PRODUCER, run["head_sha"])


def retrieve(pin: Pin, output: Path) -> None:
    require(any(os.environ.get(name) for name in TOKEN_NAMES), "Retrieve requires GH_TOKEN.")
    output.mkdir(parents=True, exist_ok=True)
    base = f"repos/{REPOSITORY}"
    gh_api(f"{base}/actions/runs/{pin.run_id}/attempts/1", output / "run.json")
    gh_api(f"{base}/actions/artifacts/{pin.artifact_id}", output / "artifact.json")
    gh_api(f"{base}/compare/{pin.ancestry_branch}...{pin.source_sha}", output / "compare.json")
    # The checks run before the (large) zip is fetched, so a wrong run, artifact or source fails cheaply.
    check_run(pin, json.loads((output / "run.json").read_text()))
    check_artifact(pin, json.loads((output / "artifact.json").read_text()))
    check_ancestry(pin, json.loads((output / "compare.json").read_text()))
    gh_api(f"{base}/actions/artifacts/{pin.artifact_id}/zip", output / "candidate.zip")
    verify_transport(pin, output)
    require_producer_attestation(pin, output)
    print(f"Fetched and verified candidate {pin.version} run {pin.run_id} artifact {pin.artifact_id} source {pin.source_sha}.")


def pin_output(pin: Pin, feed: str) -> str:
    """Step outputs for a publish job: the pinned exclusions (nuget only) and the expected count."""
    exclude = ",".join(pin.exclude_ids) if feed == "nuget" else ""
    return f"exclude_ids={exclude}\nexpected_count={expected_count(pin, feed)}\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    for name in ("validate-pin", "retrieve", "verify", "pin-output", "count", "evidence-eligible",
                 "require-published-release"):
        command = sub.add_parser(name)
        command.add_argument("--version", required=True)
        if name == "retrieve":
            command.add_argument("--output", type=Path, required=True)
        elif name == "verify":
            command.add_argument("--transport", type=Path, required=True)
            command.add_argument("--stage", type=Path)
        elif name in ("pin-output", "count"):
            command.add_argument("--feed", required=True)
            if name == "count":
                command.add_argument("--dir", type=Path, required=True)
    args = parser.parse_args(argv)
    if args.command == "require-published-release":
        sys.stdout.write(require_published_release(args.version))
        return 0
    pin = load_pin(args.version)
    if args.command == "validate-pin":
        print(f"Pin entry for {pin.version} is valid.")
    elif args.command == "retrieve":
        retrieve(pin, args.output)
    elif args.command == "verify":
        require(not any(os.environ.get(name) for name in TOKEN_NAMES), "A GitHub token must not be present while verifying or staging.")
        staged = verify_transport(pin, args.transport, args.stage)
        print(f"Verified candidate {pin.version}; staged {len([p for p in staged if p.suffix == '.nupkg'])} .nupkg files." if args.stage
              else f"Verified candidate {pin.version}.")
    elif args.command == "pin-output":
        sys.stdout.write(pin_output(pin, args.feed))
    elif args.command == "evidence-eligible":
        print("true" if has_index_attestation(pin) else "false")
    else:
        count_nupkgs(args.dir, expected_count(pin, args.feed))
    return 0


if __name__ == "__main__":
    sys.exit(main())
