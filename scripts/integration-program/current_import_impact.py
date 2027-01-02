#!/usr/bin/env python3
"""Select Slack, shared-Core and changed-source tests from the restored imported source graph."""

from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import subprocess
import sys
from pathlib import Path, PurePosixPath
from typing import Any

from apps_consumer_inventory import current_apps_projects, git_environment
from templates_product_inventory import current_templates_projects, reject_templates_source_graph
import refresh_canonical_dependency_graph as graph_reader
from release_unit_manifest import DEFAULT_UNIT_ID, get_unit, load_manifest
from product_layout import map_path

_CI = Path(__file__).resolve().parents[1] / "ci"
if str(_CI) not in sys.path:
    sys.path.insert(0, str(_CI))
from select_affected_projects import decide


ROOT = Path(__file__).resolve().parents[2]
MANIFEST = ROOT / 'docs/integration-program/release-units.json'
CORE_PROJECT = 'core/src/modules/Elsa/Elsa.csproj'
KNOWN_EXTERNAL_ELSA_PACKAGES = {"elsa.platform.packagemanifest.generator"}


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def git_output(root: Path, *arguments: str) -> str:
    result = subprocess.run(
        ["git", "-C", str(root), *arguments], env=git_environment(), text=True, capture_output=True, check=False
    )
    if result.returncode:
        raise ValueError(f"Cannot inspect source Git state: {result.stderr.strip()}")
    return result.stdout.strip()


def partition_source_graph(
    root: Path, project_names: dict[str, str], asset_documents: dict[str, dict[str, Any]],
    solution_project_paths: set[str],
) -> tuple[dict[str, str], dict[str, dict[str, Any]], dict[str, dict[str, Any]]]:
    """Keep registered image consumers outside source-reference impact accounting."""
    reject_templates_source_graph(set(project_names) | set(asset_documents) | solution_project_paths)
    independent = {project.relative_to(root).as_posix() for project in current_apps_projects(root)}
    if ({path for path in solution_project_paths if path.startswith("apps/")} != independent
            or {path for path in project_names if path.startswith("apps/")} != independent
            or not independent.issubset(asset_documents)):
        raise ValueError("Independent Apps inventory must match current tracked/filter/solution projects")
    for source, document in asset_documents.items():
        for framework in document["project"]["restore"]["frameworks"].values():
            for reference_path, reference in framework.get("projectReferences", {}).items():
                target = graph_reader._relative_path(root, reference.get("projectPath", reference_path))
                reject_templates_source_graph({target})
                if (source in independent) != (target in independent):
                    raise ValueError(f"Source-reference edge crosses independent Apps boundary: {source} -> {target}")
    return (
        {path: name for path, name in project_names.items() if path not in independent},
        {path: document for path, document in asset_documents.items() if path not in independent},
        {path: asset_documents[path] for path in sorted(independent)},
    )


def reject_unmapped_elsa_packages(asset_documents: dict[str, dict[str, Any]]) -> None:
    for project_path, document in asset_documents.items():
        for key, library in document.get("libraries", {}).items():
            package_id = key.partition("/")[0]
            if (
                library.get("type") == "package"
                and (package_id.casefold() == "elsa" or package_id.casefold().startswith("elsa."))
                and package_id.casefold() not in KNOWN_EXTERNAL_ELSA_PACKAGES
            ):
                raise ValueError(
                    f"Restored graph has an unmapped Elsa package dependency {package_id} in {project_path}"
                )


def _is_test_project(root: Path, project_path: str, framework: str) -> bool:
    result = subprocess.run(
        [
            "dotnet", "msbuild", str(root / project_path),
            f"-p:TargetFramework={framework}", "-getProperty:IsTestProject",
        ],
        cwd=root, text=True, capture_output=True, check=False, timeout=120,
    )
    if result.returncode:
        raise ValueError(
            f"Cannot evaluate IsTestProject for {project_path} ({framework}): "
            f"{result.stdout[-1000:]} {result.stderr[-1000:]}"
        )
    value = result.stdout.strip().casefold()
    if value not in {"true", "false"}:
        raise ValueError(f"MSBuild returned an invalid IsTestProject value for {project_path} ({framework}): {value!r}")
    return value == "true"


def restored_test_projects(root: Path, asset_documents: dict[str, dict[str, Any]]) -> set[str]:
    candidates = {}
    for path, document in asset_documents.items():
        if not any(key.startswith("Microsoft.NET.Test.Sdk/") for key in document.get("libraries", {})):
            continue
        frameworks = document.get("project", {}).get("restore", {}).get("frameworks", {})
        if not isinstance(frameworks, dict) or not frameworks:
            raise ValueError(f"Restored test candidate has no target frameworks: {path}")
        candidates[path] = tuple(frameworks)

    queries = [(path, framework) for path, frameworks in candidates.items() for framework in frameworks]
    with ThreadPoolExecutor(max_workers=min(8, len(queries) or 1)) as executor:
        outcomes = list(executor.map(lambda pair: _is_test_project(root, *pair), queries))

    frameworks_by_project = {path: [] for path in candidates}
    for (path, framework), outcome in zip(queries, outcomes):
        frameworks_by_project[path].append((framework, outcome))
    inconsistent = {
        path: rows for path, rows in frameworks_by_project.items()
        if len({outcome for _, outcome in rows}) > 1
    }
    if inconsistent:
        raise ValueError(f"IsTestProject differs across restored frameworks: {inconsistent}")

    tests = {path for path, rows in frameworks_by_project.items() if rows and all(outcome for _, outcome in rows)}
    if not tests or any(not path.endswith(".csproj") for path in tests):
        raise ValueError("Restored graph has no valid test projects")
    return tests


def selected_tests(
    graph: Any, asset_documents: dict[str, dict[str, Any]], *project_paths: str
) -> list[dict[str, str]]:
    roots = []
    for project_path in project_paths:
        if project_path not in asset_documents:
            raise ValueError(f"Selected project is absent from restored solution: {project_path}")
        frameworks = asset_documents[project_path]["project"]["restore"]["frameworks"]
        if not frameworks:
            raise ValueError(f"Selected project has no restored frameworks: {project_path}")
        roots.extend(("elsa-core", f"{project_path}@@{framework}") for framework in frameworks)
    selected = graph.affected_tests(roots)
    return [
        {"project": path, "framework": framework}
        for _, node in sorted(selected)
        for path, framework in [node.rsplit("@@", 1)]
    ]


def changed_files(root: Path, base: str, head: str) -> list[tuple[str, str]] | None:
    """List (status, path) pairs changed since the merge base, a rename as a deletion and an addition.

    Returns None when there is no base to compare with: it is empty or cannot be resolved, or the
    merge base is the head itself, as on the default branch.
    """
    if not base:
        return None
    try:
        merge_base = git_output(root, "merge-base", base, head)
    except ValueError as error:
        print(f"Cannot find the merge base of {base!r}: {error}", file=sys.stderr)
        return None
    if merge_base == head:
        return None
    output = git_output(root, "diff", "--name-status", "--no-renames", "-z", merge_base, head).split("\0")
    return sorted(zip(output[0::2], output[1::2]), key=lambda change: change[1])


def select_changed_source(
    graph: Any, asset_documents: dict[str, dict[str, Any]], tests: set[str],
    changes: list[tuple[str, str]] | None,
) -> dict[str, Any]:
    """Select the tests affected by the projects that own the changed files.

    Selects every test when the changes are unknown, or when the PR checks would build everything.
    """
    if changes is None:
        build, reason = "all", "no base commit to compare with"
    else:
        build, reason = decide(changes, lambda: 0)

    projects_by_directory: dict[PurePosixPath, list[str]] = {}
    for path in asset_documents:
        projects_by_directory.setdefault(PurePosixPath(path).parent, []).append(path)

    changed_projects: set[str] = set()
    without_project = []
    for _, path in changes or []:
        owner = next((parent for parent in PurePosixPath(path).parents if parent in projects_by_directory), None)
        if owner is None:
            without_project.append(path)
        else:
            changed_projects.update(projects_by_directory[owner])

    return {
        "allTestsReason": reason if build == "all" else None,
        "changedProjects": sorted(changed_projects),
        "changedFilesWithoutProject": without_project,
        "tests": selected_tests(graph, asset_documents, *(tests if build == "all" else changed_projects)),
    }


def select_scenarios(
    graph: Any, asset_documents: dict[str, dict[str, Any]], unit: dict[str, Any]
) -> dict[str, Any]:
    if unit["package_id"] != "Elsa.Slack" or unit["mapped"]["repository"] != "elsa-core":
        raise ValueError("This bounded selector accepts only the mapped Elsa.Slack release unit")
    slack_project = map_path(unit["mapped"]["project_path"])
    slack = selected_tests(graph, asset_documents, slack_project)
    shared = selected_tests(graph, asset_documents, CORE_PROJECT)
    mapped_tests = [{**row, "project_path": map_path(row["project_path"])}
                    for row in unit["mapped"]["test_projects"]]
    source_test_rows = unit["source"]["test_projects"]
    source_paths = [row["project_path"] for row in source_test_rows]
    mapped_source_paths = [row["source_project_path"] for row in mapped_tests]
    mapped_paths = [row["project_path"] for row in mapped_tests]
    if (
        len(source_paths) != len(set(source_paths))
        or len(mapped_source_paths) != len(set(mapped_source_paths))
        or len(mapped_paths) != len(set(mapped_paths))
        or set(source_paths) != set(mapped_source_paths)
    ):
        raise ValueError("Mapped Slack tests must map each source test exactly once")
    source_tests = {row["project_path"]: row["target_frameworks"] for row in source_test_rows}
    expected_slack = set()
    for row in mapped_tests:
        source_path = row["source_project_path"]
        frameworks = source_tests.get(source_path)
        if not isinstance(frameworks, list) or not frameworks:
            raise ValueError(f"Mapped Slack test has no source framework declaration: {source_path}")
        expected_slack.update((row["project_path"], framework) for framework in frameworks)
    actual_slack = {(row["project"], row["framework"]) for row in slack}
    if actual_slack != expected_slack or len(slack) != len(expected_slack):
        raise ValueError(f"Current Slack test closure differs from the release-unit manifest: {slack}")
    if not set((row["project"], row["framework"]) for row in slack).issubset(
        (row["project"], row["framework"]) for row in shared
    ):
        raise ValueError("Shared-Core test closure omits the Slack release-unit test")
    if len(shared) <= len(slack):
        raise ValueError("Shared-Core change did not expand the affected-test closure")
    return {
        "releaseUnit": unit["id"],
        "packageIdsToPack": [unit["package_id"]],
        "unchangedMqttSelectedForPack": False,
        "slackOnly": {"changedProject": slack_project, "tests": slack},
        "sharedCore": {"changedProject": CORE_PROJECT, "tests": shared},
        "testExecutionPerformed": False,
        "publicationPerformed": False,
    }


def receipt(root: Path, manifest_path: Path, expected_head: str | None, base: str | None = None) -> dict[str, Any]:
    root = root.resolve()
    head = git_output(root, "rev-parse", "HEAD")
    if expected_head and head != expected_head:
        raise ValueError(f"Expected source commit {expected_head}, checked out {head}")
    initial_status = git_output(root, "status", "--porcelain", "--untracked-files=normal")
    templates_projects = current_templates_projects(root)
    restore = subprocess.run(
        ["dotnet", "restore", str(root / "Elsa.sln"), "-p:UseProjectReferences=true"],
        cwd=root, text=True, capture_output=True, check=False, timeout=1200,
    )
    if restore.returncode:
        raise ValueError(f"Current-source restore failed: {restore.stdout[-2000:]} {restore.stderr[-2000:]}")

    entries = graph_reader.parse_solution(root / "Elsa.sln")
    separately_restored = []
    for _, path in entries:
        if ((root / path).parent / "obj/project.assets.json").is_file():
            continue
        project_restore = subprocess.run(
            ["dotnet", "restore", str(root / path), "-p:UseProjectReferences=true"],
            cwd=root, text=True, capture_output=True, check=False, timeout=1200,
        )
        if project_restore.returncode:
            raise ValueError(
                f"Solution member {path} did not restore: "
                f"{project_restore.stdout[-2000:]} {project_restore.stderr[-2000:]}"
            )
        separately_restored.append(path)
    project_names = {path: name for name, path in entries}
    assets = {path: graph_reader._assets_for_project(root, path)[1] for path in project_names}
    graph_reader._include_restored_project_references(root, project_names, assets)
    project_names, assets, independent_assets = partition_source_graph(root, project_names, assets, {path for _, path in entries})
    reject_unmapped_elsa_packages(assets)
    tests = restored_test_projects(root, assets)
    graph, _, _ = graph_reader._framework_graph(root, project_names, assets, tests)
    unit = get_unit(load_manifest(manifest_path), DEFAULT_UNIT_ID)
    scenarios = select_scenarios(graph, assets, unit)
    if base is not None:
        scenarios["changedSource"] = select_changed_source(graph, assets, tests, changed_files(root, base, head))

    final_status = git_output(root, "status", "--porcelain", "--untracked-files=normal")
    if git_output(root, "rev-parse", "HEAD") != head or initial_status != final_status:
        raise ValueError("Source revision or working-tree state changed during graph evaluation")
    asset_hashes = {
        path: sha256((root / path).parent / "obj/project.assets.json")
        for path in sorted(assets)
    }
    project_hashes = {path: sha256(root / path) for path in sorted(assets)}
    build_configs = graph_reader.ancestor_build_configs(root, set(assets))
    return {
        "schemaVersion": 1,
        "sourceRevision": head,
        "workingTreeClean": not initial_status,
        "acceptanceEligible": not initial_status,
        "solutionSha256": sha256(root / "Elsa.sln"),
        "manifestSha256": sha256(manifest_path),
        "solutionProjectCount": len(entries),
        "restoredProjectCount": len(assets),
        "independentPackageConsumers": {
            "disposition": "Registered Apps image consumers use released packages; excluded from source-reference impact, not claimed as affected-test coverage",
            "validationOwner": ".github/workflows/pr.yml#projects",
            "inventoryFilterSha256": sha256(root / "Elsa.Apps.slnf"),
            "buildConfigSha256": {path: sha256(root / path)
                                  for path in graph_reader.ancestor_build_configs(root, set(independent_assets))},
            "projectFileSha256": {path: sha256(root / path) for path in independent_assets},
            "projectAssetsSha256": {path: sha256((root / path).parent / "obj/project.assets.json")
                                    for path in independent_assets},
        },
        "independentTemplatesProduct": {
            "disposition": "Separate product solution; independent template pack and test, starter/legacy manifests are build data. No Templates restore or smoke coverage claimed by this source graph.",
            "validationOwner": ".github/workflows/pr.yml#templates",
            "inventorySha256": sha256(root / "scripts/solution/solution-groups.json"),
            "filterSha256": sha256(root / "Elsa.Templates.slnf"),
            "buildProjects": [project.relative_to(root).as_posix() for project in templates_projects],
        },
        "restoredTestProjectCount": len(tests),
        "restore": {
            "performed": True,
            "exitCode": restore.returncode,
            "separatelyRestoredSolutionMembers": separately_restored,
        },
        "projectFileSha256": project_hashes,
        "projectAssetsSha256": asset_hashes,
        "buildConfigSha256": {path: sha256(root / path) for path in build_configs},
        "scenarios": scenarios,
        "limitations": [
            "Project-reference impact is evaluated from this checkout's restored assets; runtime service effects are not inferred.",
            "Package-type Elsa dependencies in the source-reference graph other than the known package-manifest generator are rejected; the current registered Apps released-package consumers are separately accounted for and package-to-source edges are not inferred.",
            "Restored Test SDK projects are selected only when MSBuild evaluates IsTestProject=true for every restored framework.",
            "This receipt selects tests but does not execute them or publish packages.",
            "The release-unit manifest selects one Slack package; it is not a Core release package plan.",
        ],
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--manifest", type=Path, default=MANIFEST)
    parser.add_argument("--expected-head")
    parser.add_argument("--base", help="Also select the tests affected by the changes since the merge base with this "
                                       "revision, or every test when there is nothing to compare with")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        result = receipt(args.root, args.manifest, args.expected_head, args.base)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        changed_source = result["scenarios"].get("changedSource")
        if changed_source:
            print(f"Selected {len(changed_source['tests'])} test/TFM nodes for "
                  f"{len(changed_source['changedProjects'])} changed projects")
            if changed_source["allTestsReason"]:
                print(f"Selected every test: {changed_source['allTestsReason']}")
        print(
            f"Selected {len(result['scenarios']['slackOnly']['tests'])} Slack and "
            f"{len(result['scenarios']['sharedCore']['tests'])} shared-Core test/TFM nodes "
            f"at {result['sourceRevision']}; acceptanceEligible={result['acceptanceEligible']}"
        )
        return 0 if result["acceptanceEligible"] else 2
    except (OSError, ValueError, KeyError, subprocess.TimeoutExpired) as error:
        print(f"Current imported-source impact selection failed: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
