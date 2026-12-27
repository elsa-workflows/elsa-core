import dataclasses
import hashlib
import io
import json
import os
import re
import sys
import tempfile
import unittest
import unittest.mock
import zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import verify_consolidated_candidate as verify

PIN = verify.load_pin("3.10.1")
WORKFLOW = Path(__file__).resolve().parents[1] / ".github/workflows/packages.yml"
OTHER_COMMIT = "5cff67228e550b353b3483eb3b37dfdb73a41c74"


def good_run():
    return {"id": PIN.run_id, "run_attempt": 1, "head_sha": PIN.source_sha, "status": "completed",
            "conclusion": "success", "event": "workflow_dispatch", "path": ".github/workflows/prepare-consolidated-3.10.1-release-candidate.yml"}


def good_artifact():
    return {"id": PIN.artifact_id, "name": PIN.artifact_name, "expired": False, "digest": f"sha256:{PIN.archive_sha256}",
            "workflow_run": {"id": PIN.run_id, "head_sha": PIN.source_sha}}


def good_compare(status="behind"):
    return {"status": status, "merge_base_commit": {"sha": PIN.source_sha}}


def build_archive(path: Path, packages: dict[str, bytes], *, version="3.10.1", source=PIN.source_sha, tamper=None) -> str:
    files = [{"path": f"artifacts/{name}", "size": len(data), "sha256": hashlib.sha256(data).hexdigest()}
             for name, data in packages.items()]
    manifest = json.dumps({"schema": 1, "published": False, "version": version, "run_id": PIN.run_id, "run_attempt": 1,
                           "source_commit": source, "files": files}).encode()
    with zipfile.ZipFile(path, "w") as zipped:
        zipped.writestr(verify.SEAL_NAME, manifest)
        for name, data in packages.items():
            zipped.writestr(f"artifacts/{name}", (tamper or {}).get(name, data))
    return hashlib.sha256(manifest).hexdigest()


def packages(count=3, version="3.10.1"):
    result = {}
    for index in range(count):
        result[f"Pkg{index}.{version}.nupkg"] = f"nupkg {index}".encode()
        result[f"Pkg{index}.{version}.snupkg"] = f"snupkg {index}".encode()
    return result


class Stable311PinTests(unittest.TestCase):
    @staticmethod
    def pin_entry():
        entry = {
            **dataclasses.asdict(PIN),
            "ancestry_branch": "release/3.11.0",
            "tooling_sha": "d" * 40,
            "feedz_count": 251, "nuget_count": 251, "exclude_ids": [],
        }
        entry.pop("version")
        return entry

    def test_pin_binds_tooling_branch_and_inventory(self):
        entry = self.pin_entry()
        pin = verify.validate_pin_entry("3.11.0", entry)
        run = {**good_run(), "head_sha": pin.tooling_sha, "head_branch": "main",
               "path": ".github/workflows/prepare-consolidated-release-candidate.yml"}
        verify.check_run(pin, run)
        for invalid in (
            {**entry, "ancestry_branch": "main"},
            {**entry, "tooling_sha": ""},
            {**entry, "feedz_count": 231, "nuget_count": 231},
            {**entry, "nuget_count": 250, "exclude_ids": ["Elsa"]},
        ):
            with self.subTest(invalid=invalid), self.assertRaises(SystemExit):
                verify.validate_pin_entry("3.11.0", invalid)
        for change in ({"head_sha": "e" * 40}, {"head_branch": "release/3.11.0"}, {"path": good_run()["path"]}):
            with self.subTest(change=change), self.assertRaises(SystemExit):
                verify.check_run(pin, {**run, **change})

    def test_pin_allows_the_nuget_only_exclusion(self):
        entry = {**self.pin_entry(), "nuget_count": 250, "exclude_ids": ["Elsa.Platform.Integration"]}
        pin = verify.validate_pin_entry("3.11.0", entry)
        self.assertEqual((251, 250, ("Elsa.Platform.Integration",)), (pin.feedz_count, pin.nuget_count, pin.exclude_ids))
        self.assertEqual("exclude_ids=Elsa.Platform.Integration\nexpected_count=250\n", verify.pin_output(pin, "nuget"))
        self.assertEqual("exclude_ids=\nexpected_count=251\n", verify.pin_output(pin, "feedz"))

    def test_pin_rejects_any_other_exclusion_or_count(self):
        from validate_packages_id_set import expected_ids_file, load_expected_ids
        other = next(item for item in load_expected_ids(expected_ids_file("3.11.0")) if item != "Elsa.Platform.Integration")
        for change in (
            {"nuget_count": 250, "exclude_ids": [other]},
            {"nuget_count": 250, "exclude_ids": ["Not.In.Inventory"]},
            {"nuget_count": 249, "exclude_ids": ["Elsa.Platform.Integration", other]},
            {"nuget_count": 251, "exclude_ids": ["Elsa.Platform.Integration"]},
            {"nuget_count": 249, "exclude_ids": ["Elsa.Platform.Integration"]},
            {"feedz_count": 250, "nuget_count": 249, "exclude_ids": ["Elsa.Platform.Integration"]},
            {"feedz_count": 250, "nuget_count": 250, "exclude_ids": []},
        ):
            with self.subTest(change=change), self.assertRaises(SystemExit):
                verify.validate_pin_entry("3.11.0", {**self.pin_entry(), **change})


class RunAndArtifactTests(unittest.TestCase):
    def test_pinned_identity_is_accepted(self):
        verify.check_run(PIN, good_run())
        verify.check_artifact(PIN, good_artifact())

    def test_staged_3100_run_is_rejected_by_name(self):
        with self.assertRaisesRegex(SystemExit, "staged 3.10.0 candidate run"):
            verify.check_run_id(PIN, 40347931480)

    def test_any_other_run_is_rejected(self):
        for run_id in (1, 43236516382, 43236516384, 0):
            with self.subTest(run_id=run_id), self.assertRaisesRegex(SystemExit, "not the pinned 3.10.1"):
                verify.check_run_id(PIN, run_id)

    def test_staged_3100_artifact_is_rejected_by_name(self):
        with self.assertRaisesRegex(SystemExit, "staged 3.10.0 candidate artifact"):
            verify.check_artifact_id(PIN, 12664519771)

    def test_any_other_artifact_is_rejected(self):
        with self.assertRaisesRegex(SystemExit, "not the pinned 3.10.1"):
            verify.check_artifact_id(PIN, 13955429318)

    def test_run_must_have_the_pinned_source_and_succeed(self):
        for change in ({"head_sha": OTHER_COMMIT}, {"head_sha": "0" * 40}, {"conclusion": "failure"},
                       {"run_attempt": 2}, {"event": "push"}, {"path": ".github/workflows/other.yml"}):
            with self.subTest(change=change), self.assertRaises(SystemExit):
                verify.check_run(PIN, {**good_run(), **change})

    def test_both_recorded_producer_paths_are_accepted(self):
        for path in (".github/workflows/prepare-consolidated-release-candidate.yml",
                     ".github/workflows/prepare-consolidated-3.10.1-release-candidate.yml"):
            with self.subTest(path=path):
                verify.check_run(PIN, {**good_run(), "path": path})

    def test_a_run_from_main_may_pack_a_different_source_commit(self):
        main_head = "d" * 40
        verify.check_run(PIN, {**good_run(), "head_sha": main_head, "head_branch": "main",
                               "path": ".github/workflows/prepare-consolidated-release-candidate.yml"})
        verify.check_artifact(PIN, {**good_artifact(), "workflow_run": {"id": PIN.run_id, "head_sha": main_head, "head_branch": "main"}})
        for change in ({"head_branch": "feature/x"}, {"head_branch": None}, {"head_branch": "release/3.10.0"},
                       {"head_sha": "5cff67228e550b353b3483eb3b37dfdb73a41c74", "head_branch": "main"},
                       {"head_sha": "xyz", "head_branch": "main"}):
            with self.subTest(change=change), self.assertRaises(SystemExit):
                verify.check_run(PIN, {**good_run(), "head_sha": main_head, **change})
            with self.subTest(artifact=change), self.assertRaises(SystemExit):
                verify.check_artifact(PIN, {**good_artifact(), "workflow_run": {"id": PIN.run_id, "head_sha": main_head, **change}})

    def test_transport_run_and_artifact_must_come_from_the_same_commit(self):
        main_head, other_main_head = "d" * 40, "e" * 40
        run = {**good_run(), "head_sha": main_head, "head_branch": "main"}

        def attempt(artifact_head):
            with tempfile.TemporaryDirectory() as temporary:
                transport = Path(temporary)
                artifact = {**good_artifact(), "workflow_run": {"id": PIN.run_id, "head_sha": artifact_head, "head_branch": "main"}}
                for name, document in (("run.json", run), ("artifact.json", artifact), ("compare.json", good_compare("behind"))):
                    (transport / name).write_text(json.dumps(document))
                (transport / "candidate.zip").write_bytes(b"zip")
                with unittest.mock.patch.object(verify, "check_archive"), \
                        unittest.mock.patch.object(verify, "read_manifest"), \
                        unittest.mock.patch.object(verify, "sealed_packages", return_value=[]):
                    return verify.verify_transport(PIN, transport)

        self.assertEqual([], attempt(main_head))
        # Each head is acceptable alone (a commit run from main); only the mismatch between them is rejected.
        verify.check_run(PIN, run)
        verify.check_artifact(PIN, {**good_artifact(), "workflow_run": {"id": PIN.run_id, "head_sha": other_main_head, "head_branch": "main"}})
        with self.assertRaisesRegex(SystemExit, "not produced from the same commit"):
            attempt(other_main_head)

    def test_artifact_must_match_digest_name_expiry_and_run(self):
        for change in ({"digest": "sha256:" + "0" * 64}, {"name": "other"}, {"expired": True},
                       {"workflow_run": {"id": 40347931480, "head_sha": PIN.source_sha}},
                       {"workflow_run": {"id": PIN.run_id, "head_sha": OTHER_COMMIT}}):
            with self.subTest(change=change), self.assertRaises(SystemExit):
                verify.check_artifact(PIN, {**good_artifact(), **change})


class AncestryTests(unittest.TestCase):
    def test_behind_and_identical_are_on_the_release_line(self):
        verify.check_ancestry(PIN, good_compare("behind"))
        verify.check_ancestry(PIN, good_compare("identical"))

    def test_ahead_and_diverged_are_rejected(self):
        for status in ("ahead", "diverged", None):
            with self.subTest(status=status), self.assertRaisesRegex(SystemExit, "not an ancestor"):
                verify.check_ancestry(PIN, {**good_compare(), "status": status})

    def test_merge_base_must_be_the_source(self):
        with self.assertRaisesRegex(SystemExit, "merge base"):
            verify.check_ancestry(PIN, {"status": "behind", "merge_base_commit": {"sha": OTHER_COMMIT}})


class SourceTests(unittest.TestCase):
    def test_other_and_3100_sources_are_rejected(self):
        for commit in (OTHER_COMMIT, "fdf64a76bc967fe07f01fdb7fa9feb93d3086a82", "", None):
            with self.subTest(commit=commit), self.assertRaises(SystemExit):
                verify.check_source(PIN, commit, "x")


class ArchiveTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.dir = Path(self.temp.name)

    def pin_for(self, archive: Path, manifest_sha: str, count: int):
        archive_sha = hashlib.sha256(archive.read_bytes()).hexdigest()
        return dataclasses.replace(PIN, archive_sha256=archive_sha, manifest_sha256=manifest_sha, feedz_count=count, nuget_count=count - 1)

    def test_archive_hash_must_match_the_pin(self):
        archive = self.dir / "a.zip"
        build_archive(archive, packages())
        with self.assertRaisesRegex(SystemExit, "archive sha256"):
            verify.check_archive(PIN, archive)

    def test_valid_archive_is_staged_with_all_packages(self):
        archive = self.dir / "a.zip"
        manifest_sha = build_archive(archive, packages(3))
        pin = self.pin_for(archive, manifest_sha, 3)
        verify.check_archive(pin, archive)
        staged = verify.stage_packages(archive, verify.sealed_packages(pin, verify.read_manifest(pin, archive)), self.dir / "out")
        self.assertEqual(6, len(staged))
        self.assertEqual(3, len(list((self.dir / "out").glob("*.nupkg"))))

    def test_version_keyed_311_archive_requires_matching_symbol_names(self):
        version = "3.11.0"
        content = packages(251, version)
        for mismatched in (False, True):
            with self.subTest(mismatched=mismatched):
                archive = self.dir / "a.zip"
                if mismatched:
                    content[f"Other.{version}.snupkg"] = content.pop(f"Pkg1.{version}.snupkg")
                manifest_sha = build_archive(archive, content, version=version)
                pin = dataclasses.replace(self.pin_for(archive, manifest_sha, 251), version=version)
                verify.check_archive(pin, archive)
                manifest = verify.read_manifest(pin, archive)
                if mismatched:
                    with self.assertRaisesRegex(SystemExit, "missing .snupkg pairs"):
                        verify.sealed_packages(pin, manifest)
                else:
                    sealed = verify.sealed_packages(pin, manifest)
                    self.assertEqual(502, len(sealed))
                    self.assertEqual(502, len(verify.stage_packages(archive, sealed, self.dir / "out")))

    def test_manifest_hash_must_match_the_pin(self):
        archive = self.dir / "a.zip"
        build_archive(archive, packages(3))
        with self.assertRaisesRegex(SystemExit, "manifest sha256"):
            verify.read_manifest(dataclasses.replace(PIN, manifest_sha256="0" * 64), archive)

    def test_manifest_identity_and_source_are_checked(self):
        for kwargs in ({"version": "3.10.0"}, {"source": OTHER_COMMIT}):
            archive = self.dir / f"{len(kwargs)}{next(iter(kwargs))}.zip"
            manifest_sha = build_archive(archive, packages(3), **kwargs)
            with self.subTest(kwargs=kwargs), self.assertRaises(SystemExit):
                verify.read_manifest(dataclasses.replace(PIN, manifest_sha256=manifest_sha), archive)

    def test_wrong_package_count_is_rejected(self):
        archive = self.dir / "a.zip"
        manifest_sha = build_archive(archive, packages(3))
        pin = self.pin_for(archive, manifest_sha, 231)
        with self.assertRaisesRegex(SystemExit, "expected 231"):
            verify.sealed_packages(pin, verify.read_manifest(pin, archive))

    def test_package_with_another_version_is_rejected(self):
        archive = self.dir / "a.zip"
        content = packages(2)
        content.update(packages(1, "3.10.0"))
        manifest_sha = build_archive(archive, content)
        pin = self.pin_for(archive, manifest_sha, 3)
        with self.assertRaisesRegex(SystemExit, "not version 3.10.1"):
            verify.sealed_packages(pin, verify.read_manifest(pin, archive))

    def test_tampered_package_bytes_are_rejected(self):
        archive = self.dir / "a.zip"
        content = packages(3)
        manifest_sha = build_archive(archive, content, tamper={"Pkg1.3.10.1.nupkg": b"evil"})
        pin = self.pin_for(archive, manifest_sha, 3)
        with self.assertRaisesRegex(SystemExit, "hash mismatch"):
            verify.stage_packages(archive, verify.sealed_packages(pin, verify.read_manifest(pin, archive)), self.dir / "out")

    def test_nupkg_count_check(self):
        out = self.dir / "out"
        out.mkdir()
        for index in range(3):
            (out / f"Pkg{index}.3.10.1.nupkg").write_bytes(b"x")
        verify.count_nupkgs(out, 3)
        with self.assertRaisesRegex(SystemExit, "expected 230"):
            verify.count_nupkgs(out, 230)
        # The count is exact in both directions: one extra package is as wrong as a missing one.
        (out / "Extra.3.10.1.nupkg").write_bytes(b"x")
        with self.assertRaisesRegex(SystemExit, "Found 4 .nupkg files .* expected 3"):
            verify.count_nupkgs(out, 3)
        for expected in (2, 5):
            with self.subTest(expected=expected), self.assertRaises(SystemExit):
                verify.count_nupkgs(out, expected)
        verify.count_nupkgs(out, 4)

    def test_verify_refuses_a_github_token(self):
        for name in verify.TOKEN_NAMES:
            with self.subTest(name=name), unittest.mock.patch.dict(os.environ, {name: "x"}), self.assertRaises(SystemExit):
                verify.main(["verify", "--version", "3.10.1", "--transport", self.temp.name])


    def test_verify_allows_blank_token_variables(self):
        blank = {name: "" for name in verify.TOKEN_NAMES}
        with unittest.mock.patch.dict(os.environ, blank), self.assertRaisesRegex(SystemExit, "Transport directory missing"):
            verify.main(["verify", "--version", "3.10.1", "--transport", str(self.dir / "missing")])


class PinTests(unittest.TestCase):
    def test_pin_values(self):
        self.assertEqual((43236516383, 13955429317), (PIN.run_id, PIN.artifact_id))
        self.assertEqual("1a95b12fa70254831114ea517948604fb62d695b", PIN.source_sha)
        self.assertEqual((231, 230, ("Elsa.Platform.Integration",)), (PIN.feedz_count, PIN.nuget_count, PIN.exclude_ids))
        self.assertEqual("release/3.10.0", PIN.ancestry_branch)
        self.assertEqual("9c975053b3113b62eec664fcb498a776e7dedcfbbc578a1df391650541955c19", PIN.archive_sha256)
        self.assertEqual("c20fc5eee0d579055c1fd045f93cf7ef3b24468ed066c3dc124c9d1192e77d6e", PIN.manifest_sha256)
        self.assertEqual({40347931480}, verify.FORBIDDEN_RUNS)
        self.assertEqual({12664519771}, verify.FORBIDDEN_ARTIFACTS)




GOOD_ENTRY = {
    "run_id": 43236516383, "artifact_id": 13955429317, "source_sha": "1a95b12fa70254831114ea517948604fb62d695b",
    "archive_sha256": "9c975053b3113b62eec664fcb498a776e7dedcfbbc578a1df391650541955c19",
    "manifest_sha256": "c20fc5eee0d579055c1fd045f93cf7ef3b24468ed066c3dc124c9d1192e77d6e",
    "feedz_count": 231, "nuget_count": 230, "exclude_ids": ["Elsa.Platform.Integration"], "ancestry_branch": "release/3.10.0",
    "predates_index_attestation": True,
}


class PinEntryTests(unittest.TestCase):
    def test_the_committed_pin_file_is_data_only_and_valid(self):
        document = json.loads(verify.PIN_FILE.read_text(encoding="utf-8"))
        self.assertEqual(GOOD_ENTRY, document["3.10.1"])
        for version in document:
            with self.subTest(version=version):
                self.assertEqual(version, verify.load_pin(version).version)
        text = verify.PIN_FILE.read_text(encoding="utf-8")
        for rejected in ("40347931480", "12664519771", "5cff67228"):
            self.assertNotIn(rejected, text)

    def test_a_good_entry_is_accepted(self):
        pin = verify.validate_pin_entry("3.10.1", dict(GOOD_ENTRY))
        self.assertEqual(("3.10.1", 230), (pin.version, pin.nuget_count))

    def test_every_missing_field_is_rejected(self):
        for field in verify.PIN_FIELDS:
            entry = {key: value for key, value in GOOD_ENTRY.items() if key != field}
            with self.subTest(field=field), self.assertRaisesRegex(SystemExit, f"missing: {field}"):
                verify.validate_pin_entry("3.10.1", entry)

    def test_malformed_fields_are_rejected(self):
        bad = {
            "run_id": (0, -1, "1", True, 1.5, None), "artifact_id": (0, "x", False),
            "source_sha": ("1a95b12", "G" * 40, "1A95B12FA70254831114EA517948604FB62D695B", 7, ""),
            "archive_sha256": ("abc", "z" * 64, "A" * 64, None), "manifest_sha256": ("0" * 63, "0" * 65, 5),
            "feedz_count": (0, "231", -3, None), "nuget_count": (0, "230", None),
            "exclude_ids": ("Elsa.Platform.Integration", [1], ["a b"], ["Elsa", "Elsa"], [""], None),
            "ancestry_branch": ("", "a..b", "-x", 5, None),
        }
        for field, values in bad.items():
            for value in values:
                with self.subTest(field=field, value=value), self.assertRaises(SystemExit):
                    verify.validate_pin_entry("3.10.1", {**GOOD_ENTRY, field: value})

    def test_inconsistent_counts_unknown_fields_and_non_objects_are_rejected(self):
        for entry in ({**GOOD_ENTRY, "nuget_count": 231}, {**GOOD_ENTRY, "extra": 1}, [], "x", None):
            with self.subTest(entry=entry), self.assertRaises(SystemExit):
                verify.validate_pin_entry("3.10.1", entry)

    def test_an_entry_naming_the_staged_3100_candidate_is_rejected(self):
        for change in ({"run_id": 40347931480}, {"artifact_id": 12664519771}, {"source_sha": "5cff67228e550b353b3483eb3b37dfdb73a41c74"}):
            with self.subTest(change=change), self.assertRaisesRegex(SystemExit, "never be promoted"):
                verify.validate_pin_entry("3.10.1", {**GOOD_ENTRY, **change})

    def test_unknown_and_malformed_versions_are_rejected(self):
        with self.assertRaisesRegex(SystemExit, "No candidate pin for version 9.9.9"):
            verify.load_pin("9.9.9")
        for version in ("", "3.10", "latest", "3.10.1; rm -rf /", "../3.10.1",
                        "3.10.1-preview.1", "3.11.0-preview.1", "3.12.0-preview.0",
                        "3.12.0-preview.01", "3.12.0-rc1", "3.13.0-preview.1"):
            with self.subTest(version=version), self.assertRaisesRegex(SystemExit, "is not a version such as"):
                verify.load_pin(version)

    def test_supported_stable_and_preview_pins_are_accepted(self):
        entry = {
            **GOOD_ENTRY,
            "ancestry_branch": "release/3.12.0",
            "tooling_sha": "d" * 40,
            "feedz_count": 256,
            "nuget_count": 256,
            "exclude_ids": [],
        }
        entry.pop("predates_index_attestation")
        with tempfile.TemporaryDirectory() as temp:
            pin_file = Path(temp) / "pins.json"
            pin_file.write_text(json.dumps({"3.12.0": entry, "3.12.0-preview.1": entry}))
            for version in ("3.12.0", "3.12.0-preview.1"):
                with self.subTest(version=version):
                    self.assertEqual(version, verify.load_pin(version, pin_file).version)

    def test_312_pins_bind_tooling_branch_and_inventory(self):
        entry = {
            **GOOD_ENTRY,
            "ancestry_branch": "release/3.12.0",
            "tooling_sha": "d" * 40,
            "feedz_count": 256,
            "nuget_count": 255,
            "exclude_ids": ["Elsa.Platform.Integration"],
        }
        entry.pop("predates_index_attestation")
        pin = verify.validate_pin_entry("3.12.0-preview.1", entry)
        self.assertEqual("d" * 40, pin.tooling_sha)
        without_tooling = {key: value for key, value in entry.items() if key != "tooling_sha"}
        for invalid in (
            without_tooling,
            {**entry, "tooling_sha": ""},
            {**entry, "ancestry_branch": "release/3.11.0"},
            {**entry, "feedz_count": 251, "nuget_count": 250},
            {**entry, "nuget_count": 255, "exclude_ids": ["Elsa"]},
        ):
            with self.subTest(invalid=invalid), self.assertRaises(SystemExit):
                verify.validate_pin_entry("3.12.0", invalid)

    def test_pin_file_problems_are_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            pin_file = Path(temp) / "pins.json"
            for content in ("not json", "[]", json.dumps({"latest": GOOD_ENTRY}), json.dumps({"3.10.1": {}})):
                pin_file.write_text(content)
                with self.subTest(content=content), self.assertRaises(SystemExit):
                    verify.load_pin("3.10.1", pin_file)
            pin_file.write_text(json.dumps({"3.10.1": GOOD_ENTRY}))
            self.assertEqual(43236516383, verify.load_pin("3.10.1", pin_file).run_id)
            with self.assertRaises(SystemExit):
                verify.load_pin("3.10.1", Path(temp) / "missing.json")

    def test_pin_output_and_counts_come_from_the_entry(self):
        self.assertEqual("exclude_ids=Elsa.Platform.Integration\nexpected_count=230\n", verify.pin_output(PIN, "nuget"))
        self.assertEqual("exclude_ids=\nexpected_count=231\n", verify.pin_output(PIN, "feedz"))
        with self.assertRaises(SystemExit):
            verify.expected_count(PIN, "other")

    def test_validate_pin_command_needs_no_network_and_rejects_unknown_versions(self):
        self.assertEqual(0, verify.main(["validate-pin", "--version", "3.10.1"]))
        with self.assertRaises(SystemExit):
            verify.main(["validate-pin", "--version", "9.9.9"])

    def test_require_published_release_fails_closed_without_a_stable_release_matching_source(self):
        pin = verify.load_pin("3.11.3")
        release = {"tag_name": "3.11.3", "draft": False, "prerelease": False}
        commit = {"sha": pin.source_sha}
        not_found = SystemExit("GitHub API repos/elsa-workflows/elsa-core/releases/tags/3.11.3 was not found.")

        def github(path):
            if path.endswith("/releases/tags/3.11.3"):
                return dict(release)
            if path.endswith("/commits/refs/tags/3.11.3"):
                return dict(commit)
            raise AssertionError(path)

        with unittest.mock.patch.object(verify, "github_json", side_effect=github), \
                unittest.mock.patch.object(verify, "feedz_has_version", return_value=True):
            self.assertEqual(f"version=3.11.3\ntag_sha={pin.source_sha}\n",
                             verify.require_published_release("3.11.3"))

        with unittest.mock.patch.object(verify, "github_json", side_effect=not_found):
            with self.assertRaisesRegex(SystemExit, "published, non-draft GitHub Release"):
                verify.require_published_release("3.11.3")

        release["prerelease"] = True
        with unittest.mock.patch.object(verify, "github_json", side_effect=github):
            with self.assertRaisesRegex(SystemExit, "stable GitHub Release, not a prerelease"):
                verify.require_published_release("3.11.3")
        release["prerelease"] = False
        release["draft"] = True
        with unittest.mock.patch.object(verify, "github_json", side_effect=github):
            with self.assertRaisesRegex(SystemExit, "is a draft"):
                verify.require_published_release("3.11.3")
        release["draft"] = False
        commit["sha"] = "0" * 40
        with unittest.mock.patch.object(verify, "github_json", side_effect=github):
            with self.assertRaisesRegex(SystemExit, "is not the pin source_sha"):
                verify.require_published_release("3.11.3")
        commit["sha"] = pin.source_sha
        with unittest.mock.patch.object(verify, "github_json", side_effect=github), \
                unittest.mock.patch.object(verify, "feedz_has_version", return_value=False):
            with self.assertRaisesRegex(SystemExit, "is not on Feedz"):
                verify.require_published_release("3.11.3")

    def test_feedz_has_version_accepts_head_or_ranged_get(self):
        url = verify.FEEDZ_ELSA_NUPKG.format(version="3.11.3")

        class Response:
            def __init__(self, status):
                self.status = status

            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

        with unittest.mock.patch.object(verify.urllib.request, "urlopen", return_value=Response(200)) as opener:
            self.assertTrue(verify.feedz_has_version("3.11.3"))
            self.assertEqual("HEAD", opener.call_args[0][0].get_method())
        head_refused = verify.urllib.error.HTTPError(url, 405, "Method Not Allowed", {}, io.BytesIO())
        with unittest.mock.patch.object(verify.urllib.request, "urlopen",
                                        side_effect=[head_refused, Response(206)]) as opener:
            self.assertTrue(verify.feedz_has_version("3.11.3"))
            self.assertEqual(["HEAD", "GET"], [call[0][0].get_method() for call in opener.call_args_list])
        missing = verify.urllib.error.HTTPError(url, 404, "Not Found", {}, io.BytesIO())
        with unittest.mock.patch.object(verify.urllib.request, "urlopen", side_effect=missing):
            self.assertFalse(verify.feedz_has_version("3.11.3"))

    def test_feedz_has_version_reports_outages_separately_from_a_missing_package(self):
        url = verify.FEEDZ_ELSA_NUPKG.format(version="3.11.3")
        pin = verify.load_pin("3.11.3")
        release = {"tag_name": "3.11.3", "draft": False, "prerelease": False}
        commit = {"sha": pin.source_sha}

        def github(path):
            if path.endswith("/releases/tags/3.11.3"):
                return dict(release)
            if path.endswith("/commits/refs/tags/3.11.3"):
                return dict(commit)
            raise AssertionError(path)

        outage = verify.urllib.error.HTTPError(url, 503, "Service Unavailable", {}, io.BytesIO())
        with unittest.mock.patch.object(verify.urllib.request, "urlopen", side_effect=outage):
            with self.assertRaisesRegex(SystemExit, r"Feedz is unreachable for 3.11.3: HTTP 503"):
                verify.feedz_has_version("3.11.3")
        with unittest.mock.patch.object(verify, "github_json", side_effect=github), \
                unittest.mock.patch.object(verify.urllib.request, "urlopen", side_effect=outage):
            with self.assertRaisesRegex(SystemExit, r"Feedz is unreachable for 3.11.3: HTTP 503"):
                verify.require_published_release("3.11.3")
        with unittest.mock.patch.object(verify.urllib.request, "urlopen",
                                        side_effect=verify.urllib.error.URLError("timed out")):
            with self.assertRaisesRegex(SystemExit, r"Feedz is unreachable for 3.11.3: .*timed out"):
                verify.feedz_has_version("3.11.3")

    def test_github_json_uses_the_run_token_when_set(self):
        payload = json.dumps({"ok": True}).encode()

        class Response:
            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

            def read(self):
                return payload

        with unittest.mock.patch.object(verify.urllib.request, "urlopen", return_value=Response()) as opener, \
                unittest.mock.patch.dict(os.environ, {"GH_TOKEN": "run-token"}, clear=False):
            self.assertEqual({"ok": True}, verify.github_json("repos/elsa-workflows/elsa-core/releases/tags/3.11.3"))
        self.assertEqual("Bearer run-token", opener.call_args[0][0].get_header("Authorization"))


PACKAGES = Path(__file__).resolve().parents[1] / ".github/workflows/packages.yml"
WORKFLOWS = PACKAGES.parent
DELETED_WORKFLOWS = ("publish-consolidated-3.10.1-candidate.yml", "prepare-consolidated-3.10.1-release-candidate.yml",
                     "publish-consolidated-original-candidate.yml")
CANDIDATE_JOBS = ("validate_candidate_pin", "retrieve_candidate", "require_published_release",
                  "publish_candidate_feedz", "publish_candidate_nuget")


def job_text(job) -> str:
    return json.dumps(job)


def run_text(job) -> str:
    return "\n".join(step.get("run", "") for step in job["steps"])


SOURCE_CHECKOUT_INDEX = 1


class WorkflowShapeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        try:
            import yaml
        except ImportError:  # the retrieve job runs this file without PyYAML
            raise unittest.SkipTest("PyYAML not installed")
        if not PACKAGES.is_file():  # the retrieve job checks out only scripts/ and .github/release-pins/
            raise unittest.SkipTest("workflow files not checked out")
        cls.source = PACKAGES.read_text(encoding="utf-8")
        cls.workflow = yaml.safe_load(cls.source)
        cls.jobs = cls.workflow["jobs"]

    def verify_steps(self, name):
        return [step for step in self.jobs[name]["steps"] if "verify_consolidated_candidate.py verify" in step.get("run", "")]

    def test_dispatch_input_is_a_string_and_empty_by_default(self):
        spec = self.workflow[True]["workflow_dispatch"]["inputs"]["promote_candidate_version"]
        self.assertEqual(("string", ""), (spec["type"], spec["default"]))

    def test_environments(self):
        self.assertEqual("feedz-publish", self.jobs["publish_candidate_feedz"]["environment"])
        self.assertEqual("nuget-org", self.jobs["publish_candidate_nuget"]["environment"])
        for name in ("validate_candidate_pin", "retrieve_candidate", "require_published_release", "require_main_dispatch"):
            self.assertNotIn("environment", self.jobs[name])

    def test_nonpublishing_jobs_cannot_receive_publisher_credentials(self):
        # Ported from test_consolidated_executor_workflow.py (3.10.0 executor), for the packages.yml candidate jobs.
        self.assertEqual("feedz-publish", self.jobs["publish_candidate_feedz"]["environment"])
        for name in ("validate_candidate_pin", "retrieve_candidate", "require_published_release"):
            with self.subTest(job=name):
                self.assertNotIn("environment", self.jobs[name])
                self.assertNotIn("secrets.", job_text(self.jobs[name]))
        self.assertNotIn("secrets.", job_text(self.jobs["publish_candidate_feedz"]).replace("secrets.ELSA_CONSOLIDATED_FEEDZ_PUBLISH_KEY", ""))
        self.assertNotIn("GH_TOKEN", job_text(self.jobs["publish_candidate_feedz"]).replace('"GH_TOKEN": ""', ""))

    def test_retrieve_has_no_environment_secret_or_id_token(self):
        retrieve = self.jobs["retrieve_candidate"]
        self.assertNotIn("environment", retrieve)
        self.assertNotIn("secrets.", job_text(retrieve))
        self.assertNotIn("id-token", retrieve["permissions"])
        self.assertEqual({"actions": "read", "attestations": "read", "contents": "read"}, retrieve["permissions"])

    def test_only_nuget_job_requests_an_id_token(self):
        self.assertEqual("write", self.jobs["publish_candidate_nuget"]["permissions"]["id-token"])
        for name in ("validate_candidate_pin", "retrieve_candidate", "require_published_release", "publish_candidate_feedz"):
            self.assertNotIn("id-token", self.jobs[name]["permissions"])

    def test_validate_is_first_and_runs_before_any_download(self):
        validate = self.jobs["validate_candidate_pin"]
        self.assertEqual({"validate_publication_selection", "require_main_dispatch"}, set(validate["needs"]))
        first_run = next(step for step in validate["steps"] if "run" in step)
        self.assertIn("verify_consolidated_candidate.py validate-pin", first_run["run"])
        self.assertEqual({"validate_candidate_pin", "require_main_dispatch"}, set(self.jobs["retrieve_candidate"]["needs"]))
        self.assertEqual({"retrieve_candidate", "require_main_dispatch"}, set(self.jobs["publish_candidate_feedz"]["needs"]))
        self.assertEqual({"validate_candidate_pin", "retrieve_candidate",
                          "require_published_release", "require_main_dispatch"},
                         set(self.jobs["publish_candidate_nuget"]["needs"]))
        self.assertEqual({"validate_candidate_pin", "require_main_dispatch"},
                         set(self.jobs["require_published_release"]["needs"]))

    def test_verification_precedes_any_secret_or_push(self):
        for name, secret_marker in (("publish_candidate_feedz", "secrets.ELSA_CONSOLIDATED_FEEDZ_PUBLISH_KEY"),
                                    ("publish_candidate_nuget", "NuGet/login")):
            text = [job_text(step) for step in self.jobs[name]["steps"]]
            verify_at = next(i for i, t in enumerate(text) if "verify_consolidated_candidate.py verify" in t)
            guard_at = next(i for i, t in enumerate(text) if "validate_packages_id_set.py" in t)
            secret_at = next(i for i, t in enumerate(text) if secret_marker in t)
            self.assertLess(verify_at, guard_at)
            self.assertLess(guard_at, secret_at)

    def test_only_the_nuget_job_excludes_ids_and_counts_come_from_the_pin(self):
        feedz, nuget = (self.jobs[name] for name in ("publish_candidate_feedz", "publish_candidate_nuget"))
        self.assertNotIn("EXCLUDE_IDS", job_text(feedz))
        self.assertIn('count --version "$VERSION" --feed feedz', run_text(feedz))
        self.assertIn('"EXCLUDE_IDS": "${{ steps.pin.outputs.exclude_ids }}"', job_text(nuget))
        self.assertIn('count --version "$VERSION" --feed nuget', run_text(nuget))
        self.assertIn("--feed nuget >> ", run_text(nuget))
        for text in (job_text(feedz), job_text(nuget)):
            self.assertNotIn("--expect", text)
            self.assertNotIn("Elsa.Platform.Integration", text)

    def test_both_verify_steps_blank_every_token_name(self):
        for name in ("publish_candidate_feedz", "publish_candidate_nuget"):
            steps = self.verify_steps(name)
            self.assertEqual(1, len(steps), name)
            env = steps[0].get("env")
            self.assertEqual({"GITHUB_TOKEN": "", "GH_TOKEN": "", "ACTIONS_READ_TOKEN": ""}, {k: v for k, v in env.items() if k != "VERSION"}, name)

    def test_dispatch_is_main_only_and_reuses_one_resolved_sha(self):
        pin_ref = "${{ github.sha }}"
        for name in CANDIDATE_JOBS:
            checkouts = [step for step in self.jobs[name]["steps"] if str(step.get("uses", "")).startswith("actions/checkout@")]
            self.assertTrue(checkouts, name)
            for step in checkouts:
                self.assertEqual(pin_ref, step["with"]["ref"], name)
                self.assertNotIn("needs.", step["with"]["ref"], name)
        retrieve_run = run_text(self.jobs["retrieve_candidate"])
        self.assertIn("refs/heads/main", retrieve_run)
        self.assertNotIn("refs/tags/$VERSION", retrieve_run)
        self.assertIn("GITHUB_RUN_ATTEMPT", retrieve_run)
        nuget_run = run_text(self.jobs["publish_candidate_nuget"])
        self.assertIn("refs/heads/main", nuget_run)
        self.assertNotIn("refs/tags/$VERSION", nuget_run)
        resolve = self.jobs["require_main_dispatch"]
        expression = resolve["if"].strip()[3:-2].strip() if resolve["if"].startswith("${{") else resolve["if"]
        self.assertEqual(
            "github.event_name == 'workflow_dispatch' && (inputs.promote_candidate_version != '' || inputs.verify_release_evidence_version != '')",
            expression,
        )
        self.assertNotIn("outputs", resolve)
        self.assertIn("GITHUB_SHA", run_text(resolve))
        self.assertIn("PROMOTE_CANDIDATE_VERSION", job_text(self.jobs["validate_publication_selection"]))
        require = self.jobs["require_published_release"]
        self.assertNotIn("environment", require)
        self.assertIn("require-published-release", run_text(require))
        token = next(step for step in require["steps"] if "require-published-release" in step.get("run", ""))
        self.assertEqual("${{ github.token }}", token["env"]["GH_TOKEN"])

    def test_there_are_no_per_version_branches_and_versions_live_only_in_the_pin_file(self):
        for name in CANDIDATE_JOBS:
            job = self.jobs[name]
            for step in job["steps"]:
                self.assertNotIn("if", step, f"{name}: {step.get('name')}")
            self.assertNotRegex(job_text(job), r"[0-9]+\.[0-9]+\.[0-9]+")
        self.assertNotIn("if", self.jobs["retrieve_candidate"])
        self.assertNotIn("3.10.1", self.source.split("  # --- Candidate promotion")[1].split("  # --- Release evidence")[0])

    PUBLISH_TARGETS = {"publish_candidate_feedz": "feedz", "publish_candidate_nuget": "nuget"}

    def test_each_publisher_condition_names_no_version(self):
        feedz = self.jobs["publish_candidate_feedz"]["if"]
        nuget = self.jobs["publish_candidate_nuget"]["if"]
        self.assertEqual({"inputs.promote_target"}, set(re.findall(r"inputs\.[a-z_]+", feedz)))
        self.assertNotRegex(feedz, r"[0-9]+\.[0-9]+|version|always|failure|cancelled")
        self.assertIn("inputs.promote_target == 'nuget'", nuget)
        self.assertNotIn("all", nuget)
        self.assertNotRegex(nuget, r"[0-9]+\.[0-9]+|always|failure|cancelled")
        self.assertEqual({"retrieve_candidate", "require_main_dispatch"}, set(self.jobs["publish_candidate_feedz"]["needs"]))

    def publisher_event_runs(self, job, event, target="all", results=None, cancelled=False):
        """Evaluate a publisher's job condition for an event name, promote_target and needs results."""
        results = results or {}
        condition = self.jobs[job]["if"].strip()
        expression = condition[3:-2].strip() if condition.startswith("${{") else condition
        self.assertRegex(expression,
                         r"^(\s|!cancelled\(\)|&&|\|\||\(|\)|==|'[a-z_]+'|inputs\.promote_target|github\.event_name|needs\.[a-z_]+\.result)+$",
                         job)
        needs = self.jobs[job]["needs"]
        needs = [needs] if isinstance(needs, str) else needs
        if "cancelled()" not in expression and any(results.get(n, "success") != "success" for n in needs):
            return False
        python = re.sub(r"needs\.([a-z_]+)\.result", r"results.get('\1', 'success')", expression)
        python = python.replace("!cancelled()", "(not cancelled)").replace("&&", " and ").replace("||", " or ")
        python = python.replace("inputs.promote_target", "target")
        python = python.replace("github.event_name", "event")
        return eval(python, {"__builtins__": {}}, {"target": target, "event": event, "results": results, "cancelled": cancelled})

    def test_dispatch_runs_feedz_and_gated_nuget(self):
        success = {
            "validate_candidate_pin": "success",
            "retrieve_candidate": "success",
            "require_published_release": "success",
            "publish_candidate_feedz": "success",
            "require_main_dispatch": "success",
        }
        for target in ("all", "feedz"):
            self.assertTrue(self.publisher_event_runs("publish_candidate_feedz", "workflow_dispatch", target))
            self.assertFalse(self.publisher_event_runs("publish_candidate_nuget", "workflow_dispatch", target, results=success))
        self.assertFalse(self.publisher_event_runs("publish_candidate_feedz", "workflow_dispatch", "nuget"))
        nuget_only = dict(success, publish_candidate_feedz="skipped")
        self.assertTrue(self.publisher_event_runs("publish_candidate_nuget", "workflow_dispatch", "nuget", results=nuget_only))
        missing_release = dict(success, require_published_release="failure")
        self.assertFalse(self.publisher_event_runs("publish_candidate_nuget", "workflow_dispatch", "nuget", results=missing_release))
        self.assertFalse(self.publisher_event_runs("publish_candidate_nuget", "workflow_dispatch", "nuget",
                                                   results=dict(success, retrieve_candidate="failure")))
        for bogus in ("", "both", "NUGET", "nuget,feedz"):
            self.assertFalse(self.publisher_event_runs("publish_candidate_feedz", "workflow_dispatch", bogus))

    def test_promote_target_is_a_choice_defaulting_to_all_and_validation_cannot_be_skipped(self):
        import yaml
        spec = yaml.safe_load(self.source)[True]["workflow_dispatch"]["inputs"]["promote_target"]
        self.assertEqual("choice", spec["type"])
        self.assertEqual(["all", "feedz", "nuget"], spec["options"])
        self.assertEqual("all", spec["default"])
        selection = self.jobs["validate_publication_selection"]
        self.assertIn("${{ inputs.promote_target }}", job_text(selection))
        self.assertNotIn("if", selection["steps"][-1])
        # Retrieval and every verification step run whatever the target is.
        for name in ("validate_candidate_pin", "retrieve_candidate"):
            self.assertNotIn("promote_target", job_text(self.jobs[name]), name)
        for job in self.PUBLISH_TARGETS:
            for step in self.jobs[job]["steps"]:
                self.assertNotIn("if", step)

    def test_no_tag_is_created_and_docker_is_untouched(self):
        promotion = self.source.split("  # --- Candidate promotion")[1].split("  # --- Release evidence")[0]
        for text in ("git/ref/tags", "git tag", "git push", "docker"):
            self.assertNotIn(text, promotion.lower() if text == "docker" else promotion)
        self.assertNotIn("refs/tags/$VERSION", promotion)

    def test_tests_skip_on_pin_driven_dispatches(self):
        expected = "${{ inputs.promote_candidate_version == '' && inputs.verify_release_evidence_version == '' }}"
        for name in ("test_unit_integration", "test_component"):
            self.assertEqual(expected, self.jobs[name]["if"])
            self.assertNotIn("needs", self.jobs[name])

    def test_release_evidence_reuses_the_resolved_sha_and_runs_from_main(self):
        select = self.jobs["select_release_evidence"]
        self.assertIn("require_main_dispatch", select["needs"])
        self.assertNotIn("sha", select.get("outputs") or {})
        self.assertIn("github.ref == 'refs/heads/main'", select["if"])
        self.assertNotIn("github.event_name == 'release'", select["if"])
        pin_ref = "${{ github.sha }}"
        for name in ("select_release_evidence", "build_release_evidence", "consume_release_evidence"):
            checkouts = [step for step in self.jobs[name]["steps"]
                         if str(step.get("uses", "")).startswith("actions/checkout@")]
            self.assertTrue(checkouts, name)
            for step in checkouts:
                self.assertEqual(pin_ref, step["with"]["ref"], name)
                self.assertNotIn("needs.", step["with"]["ref"], name)

    def test_the_per_version_workflows_are_gone(self):
        for name in DELETED_WORKFLOWS:
            self.assertFalse((WORKFLOWS / name).exists(), name)
        for name in ("scripts/consolidated_3101_pin.py", "scripts/verify_consolidated_3101_candidate.py",
                     "scripts/test_consolidated_3101_candidate.py"):
            self.assertFalse((WORKFLOWS.parents[1] / name).exists(), name)

    def test_the_folded_prepare_workflow_takes_a_version_input_and_has_no_version_literals(self):
        import yaml
        source = (WORKFLOWS / "prepare-consolidated-release-candidate.yml").read_text(encoding="utf-8")
        inputs = yaml.safe_load(source)[True]["workflow_dispatch"]["inputs"]
        self.assertEqual({"version", "source_commit"}, set(inputs))
        self.assertEqual("string", inputs["version"]["type"])
        code = "\n".join(line for line in source.splitlines() if not line.lstrip().startswith("#") and "description:" not in line)
        self.assertNotRegex(code, r"--version [0-9]|version:\"[0-9]")
        self.assertNotIn("prepare-consolidated-3.10.1", source)
        self.assertIn(".path == \".github/workflows/prepare-consolidated-release-candidate.yml\"", source)

    def test_the_folded_prepare_workflow_runs_scripts_from_its_own_ref_and_packs_source_commit(self):
        import yaml
        source = (WORKFLOWS / "prepare-consolidated-release-candidate.yml").read_text(encoding="utf-8")
        steps = yaml.safe_load(source)["jobs"]["prepare"]["steps"]
        checkouts = [step for step in steps if str(step.get("uses", "")).startswith("actions/checkout@")]
        self.assertEqual([("tooling", "${{ github.sha }}"), ("source", "${{ needs.verify_source.outputs.verified-revision }}")],
                         [(step["with"]["path"], step["with"]["ref"]) for step in checkouts])
        self.assertEqual(0, checkouts[SOURCE_CHECKOUT_INDEX]["with"].get("fetch-depth"))
        guard = steps[0]["run"]
        self.assertIn("refs/heads/main", guard)
        for step in steps:
            run = step.get("run", "")
            self.assertNotIn("python3 scripts/", run, step.get("name"))
            if "--source-root" in run:
                self.assertIn("--source-root source", run)
        self.assertNotIn("release/3.10.0", source)
        self.assertNotIn("git checkout", source)
        jobs = yaml.safe_load(source)["jobs"]
        prepare_run = "\n".join(step.get("run", "") for step in steps)
        self.assertEqual(2, prepare_run.count('test "$(git -C source rev-parse HEAD)" = "$CANDIDATE_SOURCE"'))
        retrieve = jobs["retrieve"]
        self.assertFalse([step for step in retrieve["steps"] if "uses" in step and "checkout" in step["uses"]])
        self.assertIn('.head_branch == "main"', source)

    def test_the_release_line_is_proven_by_a_checkout_free_job_that_runs_before_prepare(self):
        import yaml
        source = (WORKFLOWS / "prepare-consolidated-release-candidate.yml").read_text(encoding="utf-8")
        jobs = yaml.safe_load(source)["jobs"]
        self.assertEqual(["verify_source", "prepare", "retrieve", "consumers", "attest_candidate"], list(jobs))
        verify_job = jobs["verify_source"]
        self.assertEqual("verify_source", jobs["prepare"]["needs"])
        self.assertEqual({"contents": "read", "actions": "none"}, verify_job["permissions"])
        self.assertFalse([step for step in verify_job["steps"] if "uses" in step], "the proof job must not run any action")
        script = "\n".join(step.get("run", "") for step in verify_job["steps"])
        self.assertNotRegex(script, r"git (checkout|fetch|clone)|python3|dotnet|npm")
        self.assertIn("refs/heads/main", script)
        self.assertIn('branch="release/$major.$minor.0"', script)
        self.assertIn('compare/$branch...$CANDIDATE_SOURCE', script)
        self.assertIn('(.status == "behind" or .status == "identical")', script)
        self.assertIn(".merge_base_commit.sha == $source", script)
        self.assertIn('test "$proven" = "$CANDIDATE_SOURCE"', script)
        env = next(step for step in verify_job["steps"] if step.get("id") == "line")["env"]
        self.assertEqual("${{ github.token }}", env["GH_TOKEN"])
        # The source is checked out at the value the proof job produced, never at the raw input.
        checkout = next(step for step in jobs["prepare"]["steps"] if step.get("with", {}).get("path") == "source")
        self.assertEqual("${{ needs.verify_source.outputs.verified-revision }}", checkout["with"]["ref"])
        self.assertNotIn("inputs.source_commit", source.split("  prepare:")[1].split("  retrieve:")[0].split("path: source")[0].split("path: tooling")[1])
        # The in-job ancestry check stays as defence in depth.
        self.assertIn('git -C source merge-base --is-ancestor "$CANDIDATE_SOURCE" "origin/$branch"', source)

    def test_no_cache_capable_setup_step_follows_the_source_checkout(self):
        import yaml
        source = (WORKFLOWS / "prepare-consolidated-release-candidate.yml").read_text(encoding="utf-8")
        for name, job in yaml.safe_load(source)["jobs"].items():
            steps = job["steps"]
            positions = [index for index, step in enumerate(steps) if step.get("with", {}).get("path") == "source"]
            for step in steps:
                action = str(step.get("uses", ""))
                if action.startswith(("actions/setup-", "actions/cache")):
                    arguments = step.get("with", {})
                    self.assertFalse(any(key.startswith("cache") for key in arguments), f"{name}: caching enabled on {action}")
                    self.assertFalse(action.startswith("actions/cache"), name)
            for position in positions:
                after = steps[position + 1:]
                self.assertFalse([step for step in after if str(step.get("uses", "")).startswith(("actions/setup-", "actions/cache"))],
                                 f"{name}: a setup or cache action follows the source checkout")
                # After the source checkout only the build and its packaging guards run: no second checkout.
                self.assertFalse([step for step in after if str(step.get("uses", "")).startswith("actions/checkout@")])


LEGACY_PIN = verify.load_pin("3.6.4")
LEGACY_SOURCE = LEGACY_PIN.source_sha
LEGACY_ENTRY = {
    "run_id": 45546881553, "artifact_id": 14993170259,
    "source_sha": "874e670e4ca405359a058bfee2ed9ef2a859d98c",
    "archive_sha256": "73da3a79cfd77afc81eddb1f8a948371a7937c48e35a63d64322a2716b3fb427",
    "legacy_release_artifact": True, "feedz_count": 44, "nuget_count": 44,
    "exclude_ids": [], "ancestry_branch": "release/3.6.4",
}


def good_legacy_run(*, conclusion="failure"):
    return {"id": LEGACY_PIN.run_id, "run_attempt": 1, "head_sha": LEGACY_PIN.source_sha,
            "head_branch": "3.6.4", "status": "completed", "conclusion": conclusion,
            "event": "release", "path": ".github/workflows/packages.yml"}


def good_legacy_artifact():
    return {"id": LEGACY_PIN.artifact_id, "name": "elsa-nuget-packages", "expired": False,
            "digest": f"sha256:{LEGACY_PIN.archive_sha256}",
            "workflow_run": {"id": LEGACY_PIN.run_id, "head_sha": LEGACY_PIN.source_sha, "head_branch": "3.6.4"}}


def make_nupkg(package_id, version, commit, url="https://github.com/elsa-workflows/elsa-core"):
    nuspec = (
        '<?xml version="1.0"?><package><metadata>'
        f"<id>{package_id}</id><version>{version}</version>"
        f'<repository type="git" url="{url}" commit="{commit}" />'
        "</metadata></package>"
    )
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as package:
        package.writestr(f"{package_id}.nuspec", nuspec)
    return buffer.getvalue()


def build_legacy_archive(path: Path, *, version="3.6.4", nuspec_version=None, commit=LEGACY_SOURCE, ids=None,
                         drop_snupkg=None, nested=False, duplicate_case=False, commit_for=None, extra=None):
    from validate_packages_id_set import expected_ids_file, load_expected_ids
    package_ids = list(ids or load_expected_ids(expected_ids_file("3.6.4")))
    files = {}
    metadata_version = version if nuspec_version is None else nuspec_version
    for package_id in package_ids:
        commit_value = (commit_for or {}).get(package_id, commit)
        name = f"{package_id}.{version}.nupkg"
        files[name] = make_nupkg(package_id, metadata_version, commit_value)
        snupkg = f"{package_id}.{version}.snupkg"
        if drop_snupkg != package_id:
            files[snupkg] = f"symbol {package_id}".encode()
    if duplicate_case:
        files["elsa.3.6.4.nupkg"] = make_nupkg("Elsa", version, commit)
        files["elsa.3.6.4.snupkg"] = b"dup"
    if extra:
        files.update(extra)
    with zipfile.ZipFile(path, "w") as archive:
        for name, data in files.items():
            archive.writestr(f"nested/{name}" if nested else name, data)
    return verify.sha256_file(path)


class LegacyReleaseArtifactTests(unittest.TestCase):
    def test_committed_legacy_pin_is_accepted(self):
        pin = verify.load_pin("3.6.4")
        self.assertTrue(pin.legacy_release_artifact)
        self.assertEqual("elsa-nuget-packages", pin.artifact_name)
        self.assertEqual((45546881553, 14993170259, 44, 44, ()),
                         (pin.run_id, pin.artifact_id, pin.feedz_count, pin.nuget_count, pin.exclude_ids))
        self.assertEqual("", pin.manifest_sha256)
        self.assertEqual("release/3.6.4", pin.ancestry_branch)
        self.assertEqual(LEGACY_ENTRY, {key: value for key, value in json.loads(verify.PIN_FILE.read_text())["3.6.4"].items()})

    def test_legacy_pin_rejects_a_manifest_field(self):
        with self.assertRaisesRegex(SystemExit, "unknown fields: manifest_sha256"):
            verify.validate_pin_entry("3.6.4", {**LEGACY_ENTRY, "manifest_sha256": "a" * 64})

    def test_legacy_run_accepts_a_failed_packages_release_and_rejects_dispatch(self):
        verify.check_run(LEGACY_PIN, good_legacy_run())
        verify.check_run(LEGACY_PIN, good_legacy_run(conclusion="success"))
        verify.check_artifact(LEGACY_PIN, good_legacy_artifact())
        for change in (
            {"event": "workflow_dispatch"},
            {"path": ".github/workflows/prepare-consolidated-release-candidate.yml"},
            {"conclusion": "cancelled"},
            {"head_sha": "1" * 40},
        ):
            with self.subTest(change=change), self.assertRaises(SystemExit):
                verify.check_run(LEGACY_PIN, {**good_legacy_run(), **change})
        with self.assertRaises(SystemExit):
            verify.check_artifact(LEGACY_PIN, {**good_legacy_artifact(), "name": PIN.artifact_name})

    def test_legacy_archive_is_staged_when_pairs_and_nuspecs_match(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive)
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            staged = Path(temp) / "stage"
            written = verify.stage_legacy_release_packages(pin, archive, staged)
            self.assertEqual(88, len(written))
            self.assertEqual(44, len(list(staged.glob("*.nupkg"))))

    def test_legacy_archive_hash_must_match_the_pin(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            build_legacy_archive(archive)
            with self.assertRaisesRegex(SystemExit, "archive sha256"):
                verify.check_archive(LEGACY_PIN, archive)

    def test_missing_symbol_package_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive, drop_snupkg="Elsa")
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaisesRegex(SystemExit, "package and symbol pairs"):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_wrong_repository_commit_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive, commit_for={"Elsa": "1" * 40})
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaisesRegex(SystemExit, "identity or source"):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_nested_package_path_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive, nested=True)
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaises(SystemExit):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_duplicate_package_id_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive, duplicate_case=True)
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaisesRegex(SystemExit, "Duplicate package IDs|package and symbol pairs"):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_wrong_package_version_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive, version="3.6.5")
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaisesRegex(SystemExit, "identity or source"):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_nuspec_version_mismatch_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive, nuspec_version="3.6.5")
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaisesRegex(SystemExit, "identity or source"):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_extra_package_pair_is_rejected(self):
        from validate_packages_id_set import expected_ids_file, load_expected_ids
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            ids = [*load_expected_ids(expected_ids_file("3.6.4")), "Elsa.Extra"]
            digest = build_legacy_archive(archive, ids=ids)
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaisesRegex(SystemExit, "package and symbol pairs"):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_stray_file_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            archive = Path(temp) / "candidate.zip"
            digest = build_legacy_archive(archive, extra={"readme.txt": b"nope"})
            pin = dataclasses.replace(LEGACY_PIN, archive_sha256=digest)
            with self.assertRaisesRegex(SystemExit, "package and symbol pairs"):
                verify.stage_legacy_release_packages(pin, archive, Path(temp) / "stage")

    def test_legacy_flag_is_rejected_on_310_and_later(self):
        with self.assertRaisesRegex(SystemExit, "cannot use legacy_release_artifact"):
            verify.validate_pin_entry("3.10.1", {**GOOD_ENTRY, "legacy_release_artifact": True})
        entry = {
            **dataclasses.asdict(PIN),
            "ancestry_branch": "release/3.11.0",
            "tooling_sha": "d" * 40,
            "feedz_count": 251, "nuget_count": 251, "exclude_ids": [],
            "legacy_release_artifact": True,
        }
        entry.pop("version")
        with self.assertRaisesRegex(SystemExit, "cannot use legacy_release_artifact"):
            verify.validate_pin_entry("3.11.0", entry)
        verify.validate_pin_entry("3.6.4", LEGACY_ENTRY)


class LegacyDispatchCandidateTests(unittest.TestCase):
    IDS = ("Elsa", "Elsa.Http")

    def _entry(self, version="3.7.2", branch="release/3.7.2", **overrides):
        entry = {
            "run_id": 60000000001,
            "artifact_id": 60000000002,
            "source_sha": "a" * 40,
            "archive_sha256": "b" * 64,
            "manifest_sha256": "c" * 64,
            "legacy_release_artifact": True,
            "feedz_count": len(self.IDS),
            "nuget_count": len(self.IDS),
            "exclude_ids": [],
            "ancestry_branch": branch,
        }
        entry.update(overrides)
        return entry

    def _patch_inventory(self, ids=None):
        expected = list(self.IDS if ids is None else ids)
        return unittest.mock.patch.multiple(
            "validate_packages_id_set",
            expected_ids_file=unittest.mock.Mock(return_value=Path("synthetic.txt")),
            load_expected_ids=unittest.mock.Mock(return_value=expected),
        )

    def _good_run(self, pin, **overrides):
        run = {
            "id": pin.run_id,
            "run_attempt": 1,
            "head_sha": pin.source_sha,
            "head_branch": pin.ancestry_branch,
            "status": "completed",
            "conclusion": "success",
            "event": "workflow_dispatch",
            "path": ".github/workflows/packages.yml",
        }
        run.update(overrides)
        return run

    def _good_artifact(self, pin, **overrides):
        artifact = {
            "id": pin.artifact_id,
            "name": f"core-candidate-{pin.source_sha}-{pin.run_id}-1",
            "expired": False,
            "digest": f"sha256:{pin.archive_sha256}",
            "workflow_run": {
                "id": pin.run_id,
                "head_sha": pin.source_sha,
                "head_branch": pin.ancestry_branch,
            },
        }
        artifact.update(overrides)
        return artifact

    def _build_sealed_archive(
        self,
        path: Path,
        *,
        version="3.7.2",
        run_id=60000000001,
        source_sha="a" * 40,
        ids=None,
        tamper_package=None,
    ):
        package_ids = list(self.IDS if ids is None else ids)
        files = []
        entries = {}
        for package_id in package_ids:
            nupkg_name = f"{package_id}.{version}.nupkg"
            snupkg_name = f"{package_id}.{version}.snupkg"
            nupkg_bytes = make_nupkg(package_id, version, source_sha)
            snupkg_bytes = f"symbol-{package_id}".encode()
            for name, data in ((nupkg_name, nupkg_bytes), (snupkg_name, snupkg_bytes)):
                digest = hashlib.sha256(data).hexdigest()
                files.append({"path": f"artifacts/{name}", "size": len(data), "sha256": digest})
                entries[f"artifacts/{name}"] = b"tampered" if tamper_package == name else data
        manifest = {
            "schema": 1,
            "published": False,
            "version": version,
            "run_id": run_id,
            "run_attempt": 1,
            "source_commit": source_sha,
            "files": files,
        }
        manifest_bytes = (json.dumps(manifest) + "\n").encode("utf-8")
        manifest_sha256 = hashlib.sha256(manifest_bytes).hexdigest()
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr("preupload-manifest.json", manifest_bytes)
            for name, data in entries.items():
                archive.writestr(name, data)
        return verify.sha256_file(path), manifest_sha256

    def test_legacy_dispatch_pin_accepted_for_37_38_39_lines(self):
        for version, branch in (("3.7.2", "release/3.7.2"), ("3.8.5", "release/3.8.5"), ("3.9.1", "release/3.9.0")):
            with self.subTest(version=version), self._patch_inventory():
                pin = verify.validate_pin_entry(version, self._entry(version=version, branch=branch))
                self.assertTrue(pin.legacy_release_artifact)
                self.assertTrue(pin.legacy_dispatch_candidate)
                self.assertEqual(f"core-candidate-{pin.source_sha}-{pin.run_id}-1", pin.artifact_name)
                self.assertEqual("c" * 64, pin.manifest_sha256)
                self.assertFalse(verify.has_index_attestation(pin))

    def test_legacy_dispatch_pin_requires_manifest_and_rejects_bad_fields(self):
        with self._patch_inventory():
            missing_manifest = self._entry()
            del missing_manifest["manifest_sha256"]
            with self.assertRaisesRegex(SystemExit, "missing: manifest_sha256"):
                verify.validate_pin_entry("3.7.2", missing_manifest)
            with self.assertRaisesRegex(SystemExit, "cannot set predates_index_attestation"):
                verify.validate_pin_entry("3.8.5", self._entry(version="3.8.5", branch="release/3.8.5", predates_index_attestation=True))
            with self.assertRaisesRegex(SystemExit, "reviewed legacy release inventory"):
                verify.validate_pin_entry("3.9.1", self._entry(version="3.9.1", branch="release/3.9.0", exclude_ids=["Elsa"], nuget_count=1))

    def test_legacy_dispatch_run_and_artifact_checks(self):
        with self._patch_inventory():
            pin = verify.validate_pin_entry("3.7.2", self._entry())
        verify.check_run(pin, self._good_run(pin))
        verify.check_artifact(pin, self._good_artifact(pin))
        for change in (
            {"event": "release"},
            {"event": "push"},
            {"conclusion": "failure"},
            {"conclusion": "cancelled"},
            {"status": "in_progress"},
            {"run_attempt": 2},
            {"path": ".github/workflows/prepare-consolidated-release-candidate.yml"},
            {"head_sha": "1" * 40},
        ):
            with self.subTest(run_change=change), self.assertRaises(SystemExit):
                verify.check_run(pin, self._good_run(pin, **change))
        for change in (
            {"name": "elsa-nuget-packages"},
            {"name": f"consolidated-candidate-{pin.source_sha}-{pin.run_id}-1"},
            {"digest": "sha256:" + "0" * 64},
            {"workflow_run": {"id": pin.run_id, "head_sha": "1" * 40, "head_branch": pin.ancestry_branch}},
        ):
            with self.subTest(artifact_change=change), self.assertRaises(SystemExit):
                verify.check_artifact(pin, self._good_artifact(pin, **change))

    def test_legacy_dispatch_verify_transport_stages_and_enforces_integrity(self):
        with tempfile.TemporaryDirectory() as temp:
            transport = Path(temp) / "transport"
            transport.mkdir()
            archive = transport / "candidate.zip"
            archive_sha, manifest_sha = self._build_sealed_archive(archive)
            with self._patch_inventory():
                pin = verify.validate_pin_entry(
                    "3.7.2",
                    self._entry(archive_sha256=archive_sha, manifest_sha256=manifest_sha),
                )
            (transport / "run.json").write_text(json.dumps(self._good_run(pin)))
            (transport / "artifact.json").write_text(json.dumps(self._good_artifact(pin)))
            (transport / "compare.json").write_text(json.dumps({
                "status": "identical",
                "merge_base_commit": {"sha": pin.source_sha},
            }))

            stage = Path(temp) / "stage"
            with self._patch_inventory():
                staged = verify.verify_transport(pin, transport, stage)
            self.assertEqual(4, len(staged))
            self.assertEqual(2, len(list(stage.glob("*.nupkg"))))

            # Tampered archive_sha256 fails
            bad_archive_pin = dataclasses.replace(pin, archive_sha256="f" * 64)
            (transport / "artifact.json").write_text(json.dumps(self._good_artifact(bad_archive_pin)))
            with self._patch_inventory(), self.assertRaisesRegex(SystemExit, "archive sha256"):
                verify.verify_transport(bad_archive_pin, transport)
            (transport / "artifact.json").write_text(json.dumps(self._good_artifact(pin)))

            # Tampered manifest_sha256 fails
            bad_manifest_pin = dataclasses.replace(pin, manifest_sha256="f" * 64)
            with self._patch_inventory(), self.assertRaisesRegex(SystemExit, "manifest sha256"):
                verify.verify_transport(bad_manifest_pin, transport)

            # Wrong ancestry fails
            (transport / "compare.json").write_text(json.dumps({
                "status": "diverged",
                "merge_base_commit": {"sha": "1" * 40},
            }))
            with self._patch_inventory(), self.assertRaisesRegex(SystemExit, "not an ancestor"):
                verify.verify_transport(pin, transport)
            (transport / "compare.json").write_text(json.dumps({
                "status": "identical",
                "merge_base_commit": {"sha": pin.source_sha},
            }))

            # Inventory ID-set mismatch fails
            with self._patch_inventory(ids=("Elsa", "Elsa.Different")), self.assertRaisesRegex(SystemExit, "reviewed inventory"):
                verify.verify_transport(pin, transport)

            # Tampered package bytes fail per-file seal check during staging
            tampered_sha, tampered_manifest_sha = self._build_sealed_archive(
                archive, tamper_package="Elsa.3.7.2.nupkg"
            )
            tampered_pin = dataclasses.replace(pin, archive_sha256=tampered_sha, manifest_sha256=tampered_manifest_sha)
            (transport / "artifact.json").write_text(json.dumps(self._good_artifact(tampered_pin)))
            with self._patch_inventory(), self.assertRaisesRegex(SystemExit, "hash mismatch"):
                verify.verify_transport(tampered_pin, transport, Path(temp) / "stage-bad")

    def test_legacy_dispatch_nuget_gate_still_requires_published_stable_release(self):
        with tempfile.TemporaryDirectory() as temp:
            pin_file = Path(temp) / "consolidated.json"
            pin_file.write_text(json.dumps({"3.7.2": self._entry()}))

            def fake_github(release_payload, tag_sha="a" * 40):
                def _get(path):
                    if path.endswith("/releases/tags/3.7.2"):
                        if release_payload is None:
                            raise SystemExit(f"GitHub API {path} was not found.")
                        return release_payload
                    if path.endswith("/commits/refs/tags/3.7.2"):
                        return {"sha": tag_sha}
                    raise AssertionError(f"Unexpected path {path}")
                return _get

            stable_release = {"tag_name": "3.7.2", "draft": False, "prerelease": False}
            with self._patch_inventory(),                  unittest.mock.patch.object(verify, "github_json", side_effect=fake_github(stable_release)),                  unittest.mock.patch.object(verify, "feedz_has_version", return_value=True):
                out = verify.require_published_release("3.7.2", pin_file)
                self.assertIn("version=3.7.2", out)

            for label, payload, tag_sha, feedz, pattern in (
                ("missing", None, "a" * 40, True, "requires a published, non-draft GitHub Release"),
                ("draft", {**stable_release, "draft": True}, "a" * 40, True, "is a draft"),
                ("prerelease", {**stable_release, "prerelease": True}, "a" * 40, True, "not a prerelease"),
                ("wrong_sha", stable_release, "1" * 40, True, "is not the pin source_sha"),
                ("missing_feedz", stable_release, "a" * 40, False, "is not on Feedz"),
            ):
                with self.subTest(case=label), self._patch_inventory(),                      unittest.mock.patch.object(verify, "github_json", side_effect=fake_github(payload, tag_sha)),                      unittest.mock.patch.object(verify, "feedz_has_version", return_value=feedz),                      self.assertRaisesRegex(SystemExit, pattern):
                    verify.require_published_release("3.7.2", pin_file)


class IndexAttestationPinTests(unittest.TestCase):
    SYNTHETIC_3110 = {
        "run_id": 9000000001,
        "artifact_id": 9000000002,
        "source_sha": "b" * 40,
        "archive_sha256": "c" * 64,
        "manifest_sha256": "d" * 64,
        "feedz_count": 251,
        "nuget_count": 251,
        "exclude_ids": [],
        "ancestry_branch": "release/3.11.0",
        "tooling_sha": "e" * 40,
    }

    def setUp(self):
        self.normal_entry = {key: value for key, value in GOOD_ENTRY.items() if key != "predates_index_attestation"}
        self.transport = Path(tempfile.mkdtemp())
        self.addCleanup(lambda: __import__("shutil").rmtree(self.transport, ignore_errors=True))

    def synthetic_3110(self, **overrides):
        entry = {**self.SYNTHETIC_3110, "predates_index_attestation": True}
        entry.update(overrides)
        return entry

    def write_candidate_without_index(self):
        (self.transport / "run.json").write_text(json.dumps({"head_sha": "e" * 40, "run_attempt": 1}))
        with zipfile.ZipFile(self.transport / "candidate.zip", "w") as archive:
            archive.writestr("verified-artifacts.json", "{}")

    def require_skips_attestation(self, pin):
        with unittest.mock.patch("nuget_release_evidence.verify_attestation") as mocked:
            verify.require_producer_attestation(pin, self.transport)
        mocked.assert_not_called()

    def cli_eligible(self, version):
        from io import StringIO
        buffer = StringIO()
        with unittest.mock.patch("sys.stdout", buffer):
            self.assertEqual(0, verify.main(["evidence-eligible", "--version", version]))
        return buffer.getvalue()

    def test_committed_exempt_pins_skip_retrieve_and_select(self):
        for version in ("3.6.4", "3.10.1", "3.10.2", "3.10.3"):
            with self.subTest(version=version):
                pin = verify.load_pin(version)
                self.assertFalse(verify.has_index_attestation(pin))
                if version == "3.6.4":
                    self.assertTrue(pin.legacy_release_artifact)
                    self.assertFalse(pin.predates_index_attestation)
                else:
                    self.assertTrue(pin.predates_index_attestation)
                    self.assertFalse(pin.legacy_release_artifact)
                self.assertEqual(0, verify.main(["validate-pin", "--version", version]))
                self.assertEqual("false\n", self.cli_eligible(version))
                self.write_candidate_without_index()
                self.require_skips_attestation(pin)

    def test_flagged_synthetic_3110_skips_retrieve(self):
        pin = verify.validate_pin_entry("3.11.0", self.synthetic_3110())
        self.assertEqual((pin.run_id, pin.artifact_id), (9000000001, 9000000002))
        self.assertTrue(pin.predates_index_attestation)
        self.assertFalse(verify.has_index_attestation(pin))
        self.write_candidate_without_index()
        self.require_skips_attestation(pin)

    def test_flagged_pin_with_an_index_is_rejected(self):
        pin = verify.validate_pin_entry("3.11.0", self.synthetic_3110())
        (self.transport / "run.json").write_text(json.dumps({"head_sha": "e" * 40, "run_attempt": 1}))
        with zipfile.ZipFile(self.transport / "candidate.zip", "w") as archive:
            archive.writestr("release-evidence/candidate-index.json", b"{}")
        with self.assertRaisesRegex(SystemExit, re.escape(verify.unexpected_candidate_index_message(pin))):
            verify.require_producer_attestation(pin, self.transport)

    def test_unflagged_pin_without_an_index_fails_retrieve_with_a_named_message(self):
        entry = self.synthetic_3110()
        del entry["predates_index_attestation"]
        pin = verify.validate_pin_entry("3.11.0", entry)
        self.assertTrue(verify.has_index_attestation(pin))
        self.write_candidate_without_index()
        with self.assertRaisesRegex(SystemExit, re.escape(verify.missing_candidate_index_message(pin))):
            verify.require_producer_attestation(pin, self.transport)

    def test_assemble_fails_with_the_same_named_message_when_the_index_is_missing(self):
        import nuget_release_evidence as evidence
        entry = self.synthetic_3110()
        del entry["predates_index_attestation"]
        pin = verify.validate_pin_entry("3.11.0", entry)
        self.write_candidate_without_index()
        with unittest.mock.patch.object(verify, "verify_transport", return_value=[]):
            with self.assertRaisesRegex(ValueError, re.escape(verify.missing_candidate_index_message(pin))):
                evidence.extract_index(pin, self.transport, self.transport / "stage", self.transport / "bundle.zip")

    def test_a_normal_pin_requires_the_attestation_and_is_evidence_eligible(self):
        pin = verify.validate_pin_entry("3.10.1", self.normal_entry)
        self.assertFalse(pin.predates_index_attestation)
        self.assertFalse(pin.legacy_release_artifact)
        self.assertTrue(verify.has_index_attestation(pin))
        (self.transport / "run.json").write_text(json.dumps({"head_sha": "e" * 40}))
        with zipfile.ZipFile(self.transport / "candidate.zip", "w") as archive:
            archive.writestr("release-evidence/candidate-index.json", b"{}")
        with unittest.mock.patch("nuget_release_evidence.verify_attestation") as mocked:
            verify.require_producer_attestation(pin, self.transport)
        mocked.assert_called_once()

    def test_loader_rejects_a_non_bool_flag_and_the_flag_on_a_legacy_pin(self):
        for value in ("true", 1, None, "yes"):
            with self.subTest(value=value), self.assertRaisesRegex(SystemExit, "predates_index_attestation must be a boolean"):
                verify.validate_pin_entry("3.10.1", {**self.normal_entry, "predates_index_attestation": value})
        with self.assertRaisesRegex(SystemExit, "cannot set predates_index_attestation on a legacy_release_artifact pin"):
            verify.validate_pin_entry("3.6.4", {**LEGACY_ENTRY, "predates_index_attestation": True})

    def test_admit_script_skips_ineligible_pins_and_has_no_version_regex(self):
        import yaml
        source = (Path(__file__).resolve().parents[1] / ".github/workflows/packages.yml").read_text(encoding="utf-8")
        self.assertNotIn(r"^3\.(10|11)\.", source)
        script = yaml.safe_load(source)["jobs"]["select_release_evidence"]["steps"][-1]["run"]
        self.assertIn("evidence-eligible", script)
        self.assertIn('eligible=$(python3 scripts/verify_consolidated_candidate.py evidence-eligible --version "$VERSION")', script)
        self.assertIn('if [[ "$eligible" != true ]]; then', script)
        self.assertNotIn('if [[ "$(python3', script)
        self.assertIn("version=", script)
        self.assertIn("VERIFY", script)
        self.assertIn("has no index attestation; skipping release evidence.", script)
        self.assertIn("Re-verify of $VERSION is not evidence-eligible: the pin has no index attestation.", script)
        self.assertIn("3.12.0", source)
        self.assertNotIn("for example 3.10.3", source)
        self.assertIn("predates_index_attestation cannot be re-verified", source)


if __name__ == "__main__":
    unittest.main()
