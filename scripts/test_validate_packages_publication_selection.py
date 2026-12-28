import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from validate_packages_publication_selection import legacy_release_pin_versions, release_version, selection_errors

SCRIPT = Path(__file__).with_name("validate_packages_publication_selection.py")

ACCEPTED = (
    ("refs/heads/main", set()),
    ("refs/heads/main", {"feedz"}),
    ("refs/heads/feat/new-activity", {"feedz"}),
    ("refs/tags/3.8.4", set()),
    ("refs/tags/3.10.0-rc1", {"npm"}),
    ("refs/tags/3.10.0-rc1", {"feedz"}),
    ("refs/tags/3.10.1-preview.2", {"feedz"}),
    ("refs/heads/main", {"coverage"}),
    ("refs/heads/release/3.6.1", {"coverage"}),
    ("refs/heads/main", {"feedz", "coverage"}),
)

# Each rejection names the reason it must be rejected for, so a case cannot pass on an unrelated error.
REJECTED = (
    ("refs/heads/main", {"nuget"}, "published GitHub Release"),
    ("refs/heads/main", {"npm"}, "requires a release tag"),
    ("refs/heads/3.8.5", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.8.5", {"feedz"}, "limited to 3.10.x prerelease"),
    ("refs/tags/3.8.5", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.6.4", {"nuget"}, "published GitHub Release"),
    ("refs/tags/03.6.4", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.6.4", {"npm"}, "does not publish Studio npm"),
    ("refs/tags/3.11.0", {"nuget"}, "published GitHub Release"),
    ("refs/tags/03.11.0", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.11.0-preview.1", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.10.0", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.10.0-rc1", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.8.0-rc2", {"feedz"}, "limited to 3.10.x prerelease"),
    ("refs/tags/3.10.0", {"feedz"}, "owned by the candidate promotion mode"),
    ("refs/tags/3.10.0", {"npm"}, "fail-closed"),
    ("refs/tags/3.10.1", {"feedz"}, "owned by the candidate promotion mode"),
    ("refs/tags/3.10.0", {"feedz", "nuget"}, "published GitHub Release"),
    ("refs/tags/03.10.0", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.010.0", {"feedz"}, "canonical 3.10."),
    ("refs/tags/3.10.01", {"nuget"}, "published GitHub Release"),
    ("refs/tags/3.10.01", {"feedz"}, "canonical patch number"),
    ("refs/tags/3.10.01-rc1", {"nuget"}, "published GitHub Release"),
    ("refs/tags/v3.10.0", set(), "not a release version"),
    ("refs/tags/v3.10.0", {"feedz"}, "not a release version"),
    ("refs/tags/v3.8.5", {"nuget"}, "not a release version"),
    ("refs/tags/test-1", set(), "not a release version"),
    ("refs/tags/test-1", {"nuget"}, "not a release version"),
    ("refs/tags/3.8", {"nuget"}, "not a release version"),
    ("refs/tags/3.8.5-", {"nuget"}, "not a release version"),
    ("refs/tags/3.8.5+build.1", {"nuget"}, "not a release version"),
    ("refs/tags/3.8.5-rc..1", {"nuget"}, "not a release version"),
    ("refs/heads/develop/3.6.1", {"coverage"}, "Coverage deployment requires"),
    ("refs/heads/feature/coverage", {"coverage"}, "Coverage deployment requires"),
    ("refs/heads/release/3.8.4", {"coverage"}, "Coverage deployment requires"),
    ("refs/tags/3.8.5", {"coverage"}, "Coverage deployment requires"),
    ("refs/pull/1/merge", set(), "neither a branch nor a tag"),
)


def errors(ref, selected, exclude_ids=None, promote=None, target="all", verify=None):
    return selection_errors(
        ref,
        feedz="feedz" in selected,
        nuget="nuget" in selected,
        npm="npm" in selected,
        coverage="coverage" in selected,
        exclude_ids=exclude_ids,
        promote=promote,
        target=target,
        verify=verify,
    )


class SelectionErrorsTests(unittest.TestCase):

    def test_release_version_strips_leading_zeros_and_prerelease_suffix(self):
        self.assertEqual("3.6.4", release_version("3.6.4"))
        self.assertEqual("3.6.4", release_version("03.6.4"))
        self.assertEqual("3.8.0", release_version("3.8.0-rc2"))

    def test_missing_pin_file_fails_closed(self):
        with tempfile.TemporaryDirectory() as temp:
            missing = Path(temp) / "consolidated.json"
            with self.assertRaisesRegex(SystemExit, "is missing"):
                legacy_release_pin_versions(missing)

    def test_invalid_json_pin_file_fails_closed(self):
        with tempfile.TemporaryDirectory() as temp:
            pin_file = Path(temp) / "consolidated.json"
            pin_file.write_text("{not json", encoding="utf-8")
            with self.assertRaisesRegex(SystemExit, "is unreadable"):
                legacy_release_pin_versions(pin_file)

    def test_non_object_pin_file_fails_closed(self):
        with tempfile.TemporaryDirectory() as temp:
            pin_file = Path(temp) / "consolidated.json"
            pin_file.write_text("[]", encoding="utf-8")
            with self.assertRaisesRegex(SystemExit, "must be an object"):
                legacy_release_pin_versions(pin_file)

    def test_tag_run_for_legacy_pinned_364_cannot_dispatch_nuget(self):
        self.assertIn("published GitHub Release", " ".join(errors("refs/tags/3.6.4", {"nuget"})))

    def test_accepts_matching_selections(self):
        for ref, selected in ACCEPTED:
            with self.subTest(ref=ref, selected=sorted(selected)):
                self.assertEqual([], errors(ref, selected))

    def test_candidate_optins_and_artifact_selectors_have_no_publisher_route(self):
        workflow = (SCRIPT.parents[1] / ".github/workflows/packages.yml").read_text()
        self.assertNotIn("ConsolidatedReleaseCandidate", workflow)
        self.assertNotIn("CONSOLIDATED_RELEASE_CANDIDATE", workflow)
        self.assertNotIn("build_studio_clientlibs.sh", workflow)
        self.assertIn("stage_consolidated_candidate_nupkgs.py", workflow)
        for selector in ("candidate_artifact_id:", "candidate_run_id:", "candidate_workflow:"):
            self.assertNotIn(selector, workflow)
        for selector in ("candidate", "candidate_artifact_id", "candidate_run_id", "candidate_workflow"):
            with self.subTest(selector=selector), self.assertRaises(TypeError):
                selection_errors("refs/tags/3.10.0", **{selector: True})
        self.assertIn("owned by the candidate promotion mode", " ".join(errors("refs/tags/3.10.0", {"feedz"})))
        self.assertIn("published GitHub Release", " ".join(errors("refs/tags/3.10.0", {"nuget"})))
        self.assertEqual([], errors("refs/tags/3.10.0-rc1", {"feedz"}))
        self.assertIn("published GitHub Release", " ".join(errors("refs/tags/3.8.5", {"nuget"})))
        self.assertIn("published GitHub Release", " ".join(errors("refs/tags/3.9.1", {"nuget"})))
        self.assertIn(
            "exclude_ids is not accepted on workflow_dispatch",
            " ".join(errors("refs/tags/3.10.0", set(), exclude_ids="Elsa")),
        )
        self.assertIn(
            "exclude_ids is not accepted on workflow_dispatch",
            " ".join(errors("refs/tags/3.10.0-rc1", {"feedz"}, exclude_ids="Elsa")),
        )

    def test_candidate_promotion_is_main_only_and_exclusive(self):
        for version in ("3.10.1", "3.10.2", "3.11.0", "3.12.0", "3.12.4", "3.12.0-preview.1", "3.12.4-preview.12"):
            with self.subTest(accepted=version):
                self.assertEqual([], errors("refs/heads/main", set(), promote=version))
        self.assertEqual([], errors("refs/heads/main", set(), promote="3.6.4"))
        self.assertEqual([], errors("refs/heads/main", set(), promote="3.6.4", target="nuget"))
        self.assertIn("requires refs/heads/main", " ".join(errors("refs/heads/release/3.11.0", set(), promote="3.11.0")))
        for ref in ("refs/heads/release/3.10.0", "refs/heads/feature/x", "refs/tags/3.10.1", "refs/tags/3.10.0"):
            with self.subTest(ref=ref):
                self.assertIn("requires refs/heads/main", " ".join(errors(ref, set(), promote="3.10.1")))
        for selected in ({"feedz"}, {"nuget"}, {"npm"}, {"coverage"}):
            with self.subTest(selected=sorted(selected)):
                self.assertIn("cannot be combined", " ".join(errors("refs/heads/main", selected, promote="3.10.1")))
        self.assertIn("cannot be combined with exclude_ids",
                      " ".join(errors("refs/heads/main", set(), exclude_ids="Elsa", promote="3.10.1")))
        for version in ("latest", "3.10", "3.10.1-rc1", "3.10.1;x", "3.10.1-preview.1", "3.11.0-preview.1",
                        "3.12.0-preview.0", "3.12.0-preview.01", "3.12.0-rc1", "3.13.0", "3.12.1-preview.1;x"):
            with self.subTest(version=version):
                self.assertIn("is not a version", " ".join(errors("refs/heads/main", set(), promote=version)))

    def test_promote_target_accepts_all_feedz_and_nuget(self):
        for target in ("all", "feedz", "nuget"):
            with self.subTest(target=target):
                self.assertEqual([], errors("refs/heads/main", set(), promote="3.10.1", target=target))
        self.assertEqual([], errors("refs/heads/main", set()))

    def test_promote_target_fails_closed_on_an_unknown_value(self):
        for target in ("", "both", "NUGET", "nuget,feedz", "npm", " feedz"):
            for promote in ("3.10.1", None):
                with self.subTest(target=target, promote=promote):
                    self.assertIn("must be one of all, feedz, nuget",
                                  " ".join(errors("refs/heads/main", set(), promote=promote, target=target)))

    def test_a_single_target_needs_a_promotion(self):
        for target in ("feedz", "nuget"):
            with self.subTest(target=target):
                self.assertIn("only accepted together with promote_candidate_version",
                              " ".join(errors("refs/heads/main", set(), target=target)))
                self.assertIn("only accepted together",
                              " ".join(errors("refs/tags/3.10.0", {"nuget"}, target=target)))

    def test_rejects_mismatched_selections_for_the_stated_reason(self):
        for ref, selected, reason in REJECTED:
            with self.subTest(ref=ref, selected=sorted(selected)):
                self.assertIn(reason, " ".join(errors(ref, selected)))


class SelectionScriptTests(unittest.TestCase):
    """The job runs the script with the ref and inputs in its environment."""

    def run_script(self, ref, feedz="false", nuget="false", npm="false", coverage="false", exclude_ids="", promote="", target="all", verify=""):
        env = {
            **os.environ,
            "REF": ref,
            "PUBLISH_PREVIEW_FEEDZ": feedz,
            "PUBLISH_NUGET": nuget,
            "PUBLISH_NPM": npm,
            "DEPLOY_COVERAGE": coverage,
            "EXCLUDE_IDS": exclude_ids,
            "PROMOTE_CANDIDATE_VERSION": promote,
            "PROMOTE_TARGET": target,
            "VERIFY_RELEASE_EVIDENCE_VERSION": verify,
        }
        return subprocess.run([sys.executable, str(SCRIPT)], env=env, capture_output=True, text=True)

    def test_accepted_selection_exits_zero(self):
        cases = (
            ("refs/heads/main", {"promote": "3.10.1"}),
            ("refs/heads/main", {"promote": "3.12.0"}),
            ("refs/heads/main", {"promote": "3.12.0-preview.1"}),
            ("refs/tags/3.10.0-rc1", {"feedz": "true"}),
        )
        for ref, kwargs in cases:
            with self.subTest(ref=ref, kwargs=kwargs):
                result = self.run_script(ref, **kwargs)
                self.assertEqual(0, result.returncode, result.stderr)

    def test_rejected_selection_fails_the_step_with_its_reason(self):
        result = self.run_script("refs/tags/3.8.5", feedz="true")
        self.assertEqual(1, result.returncode)
        self.assertIn("limited to 3.10.x", result.stderr)

    def test_input_that_is_not_a_boolean_fails_the_step(self):
        for value in ("", "True", "yes"):
            with self.subTest(value=value):
                result = self.run_script("refs/heads/main", nuget=value)
                self.assertNotEqual(0, result.returncode)
                self.assertIn("PUBLISH_NUGET must be 'true' or 'false'", result.stderr)

    def test_promote_target_in_the_environment(self):
        for target in ("all", "feedz"):
            result = self.run_script("refs/heads/main", promote="3.10.1", target=target)
            self.assertEqual(0, result.returncode, result.stderr)
        nuget_target = self.run_script("refs/heads/main", promote="3.10.1", target="nuget")
        self.assertEqual(0, nuget_target.returncode, nuget_target.stderr)
        for target in ("", "both"):
            result = self.run_script("refs/heads/main", promote="3.10.1", target=target)
            self.assertEqual(1, result.returncode)
            self.assertIn("promote_target", result.stderr)
        self.assertEqual(1, self.run_script("refs/heads/main", target="nuget").returncode)

    def test_publish_nuget_dispatch_is_rejected(self):
        result = self.run_script("refs/tags/3.10.0", nuget="true")
        self.assertEqual(1, result.returncode)
        self.assertIn("published GitHub Release", result.stderr)

    def test_candidate_promotion_runs_from_main_only(self):
        accepted = self.run_script("refs/heads/main", promote="3.10.1")
        self.assertEqual(0, accepted.returncode, accepted.stderr)
        rejected = self.run_script("refs/heads/release/3.10.0", promote="3.10.1")
        self.assertEqual(1, rejected.returncode)
        self.assertIn("requires refs/heads/main", rejected.stderr)

    def test_exclude_ids_is_rejected_on_dispatch(self):
        rejected = self.run_script("refs/tags/3.10.0", exclude_ids="Elsa")
        self.assertEqual(1, rejected.returncode)
        self.assertIn("exclude_ids is not accepted on workflow_dispatch", rejected.stderr)
        rejected = self.run_script("refs/tags/3.10.0-rc1", nuget="true", exclude_ids="Elsa")
        self.assertEqual(1, rejected.returncode)
        self.assertIn("exclude_ids is not accepted on workflow_dispatch", rejected.stderr)

    def test_release_evidence_reverify_is_main_only_and_exclusive(self):
        self.assertEqual([], errors("refs/heads/main", set(), verify="3.10.3"))
        self.assertEqual([], errors("refs/heads/main", set(), verify="3.12.0"))
        self.assertTrue(any("not a version" in error for error in errors("refs/heads/main", set(), verify="3.12.0-preview.1")))
        self.assertTrue(any("requires refs/heads/main" in error for error in errors("refs/tags/3.10.3", set(), verify="3.10.3")))
        self.assertTrue(any("promote_candidate_version" in error for error in errors("refs/heads/main", set(), promote="3.10.3", verify="3.10.3")))
        self.assertTrue(any("publish_nuget" in error for error in errors("refs/heads/main", {"nuget"}, verify="3.10.3")))
        self.assertTrue(any("not a version" in error for error in errors("refs/heads/main", set(), verify="3.6.4")))
        accepted = self.run_script("refs/heads/main", verify="3.10.3")
        self.assertEqual(0, accepted.returncode, accepted.stderr)
        rejected = self.run_script("refs/heads/main", promote="3.10.3", verify="3.10.3")
        self.assertEqual(1, rejected.returncode)
        self.assertIn("promote_candidate_version", rejected.stderr)


    def test_legacy_dispatch_pins_are_allowed_for_main_promotion(self):
        import json
        import unittest.mock
        import validate_packages_publication_selection as module

        with tempfile.TemporaryDirectory() as temp:
            pin_file = Path(temp) / "consolidated.json"
            pin_file.write_text(json.dumps({
                "3.7.2": {"legacy_release_artifact": True},
                "3.8.5": {"legacy_release_artifact": True},
                "3.9.1": {"legacy_release_artifact": True},
            }))
            with unittest.mock.patch.object(
                module,
                "legacy_release_pin_versions",
                side_effect=lambda: legacy_release_pin_versions(pin_file),
            ):
                for version in ("3.7.2", "3.8.5", "3.9.1"):
                    for target in ("all", "feedz", "nuget"):
                        with self.subTest(version=version, target=target):
                            self.assertEqual([], errors("refs/heads/main", set(), promote=version, target=target))
                    self.assertTrue(any("requires refs/heads/main" in e for e in errors(f"refs/heads/release/{version}", set(), promote=version)))
                self.assertTrue(any("not a version" in e for e in errors("refs/heads/main", set(), promote="3.7.3")))


if __name__ == "__main__":
    unittest.main()
