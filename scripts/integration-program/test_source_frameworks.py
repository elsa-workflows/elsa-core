from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import source_frameworks as frameworks

REPOSITORY = Path(__file__).resolve().parents[2]
NET8_10 = ("net8.0", "net9.0", "net10.0")
NET9_10 = ("net9.0", "net10.0")


def write_product_props(root: Path, tfms: str) -> None:
    """Give a fake source tree the three product Directory.Build.props files with the given TargetFrameworks."""
    for relative in frameworks.PRODUCT_PROPS:
        path = root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(f"<Project><PropertyGroup><TargetFrameworks>{tfms}</TargetFrameworks></PropertyGroup></Project>")


class SourceFrameworksTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.root = Path(self.directory.name)
        self.addCleanup(self.directory.cleanup)

    def test_reads_whatever_the_source_declares(self):
        for tfms, expected in (("net8.0;net9.0;net10.0", ("net8.0", "net9.0", "net10.0")),
                               ("net9.0;net10.0", ("net9.0", "net10.0"))):
            write_product_props(self.root, tfms)
            self.assertEqual(frameworks.source_frameworks(self.root), expected)

    def test_rejects_products_that_disagree(self):
        write_product_props(self.root, "net8.0;net9.0;net10.0")
        (self.root / frameworks.PRODUCT_PROPS[2]).write_text(
            "<Project><TargetFrameworks>net9.0;net10.0</TargetFrameworks></Project>")
        with self.assertRaisesRegex(ValueError, "disagree"):
            frameworks.source_frameworks(self.root)

    def test_rejects_missing_duplicate_or_malformed_lists(self):
        for text in ("<Project/>", "<Project><TargetFrameworks>net9.0</TargetFrameworks><TargetFrameworks>net9.0</TargetFrameworks></Project>",
                     "<Project><TargetFrameworks>net9.0;net9.0</TargetFrameworks></Project>",
                     "<Project><TargetFrameworks>netstandard2.0</TargetFrameworks></Project>",
                     "<Project><TargetFrameworks></TargetFrameworks></Project>"):
            path = self.root / "Directory.Build.props"
            path.write_text(text)
            with self.assertRaises(ValueError, msg=text):
                frameworks.props_frameworks(path)

    def test_manifest_frameworks_come_from_the_props_at_the_source_commit_not_the_elsa_row(self):
        manifest = {"source_commit": "a" * 40, "packages": [{"id": "Elsa", "frameworks": ["net9.0"]}]}
        with patch.object(frameworks, "source_frameworks_at", return_value=NET9_10) as at:
            # The Elsa row is checked against the props default like any other row, so it cannot narrow it.
            with self.assertRaisesRegex(ValueError, r"Package Elsa targets \['net9.0'\]"):
                frameworks.manifest_frameworks(manifest, REPOSITORY)
            manifest["packages"][0]["frameworks"] = list(NET9_10)
            self.assertEqual(frameworks.manifest_frameworks(manifest, REPOSITORY), NET9_10)
            at.assert_called_with("a" * 40, REPOSITORY)

    def test_source_frameworks_at_reads_the_props_of_a_real_commit(self):
        head = subprocess.check_output(["git", "-C", str(REPOSITORY), "rev-parse", "HEAD"], text=True).strip()
        self.assertEqual(frameworks.source_frameworks_at(head, REPOSITORY), frameworks.source_frameworks(REPOSITORY))
        for commit in ("", "HEAD", "0" * 40):
            with self.assertRaises(ValueError):
                frameworks.source_frameworks_at(commit, REPOSITORY)

    def test_a_package_that_differs_from_the_product_default_fails_unless_listed(self):
        manifest = {"source_commit": "a" * 40,
                    "packages": [{"id": "Elsa", "frameworks": ["net9.0", "net10.0"]},
                                 {"id": "Elsa.Slack", "frameworks": ["net9.0"]}]}
        with patch.object(frameworks, "source_frameworks_at", return_value=NET9_10):
            with self.assertRaisesRegex(ValueError, "Elsa.Slack .*expected set is \\['net9.0', 'net10.0'\\]"):
                frameworks.manifest_frameworks(manifest, REPOSITORY)
            # The MySQL providers are on the reviewed list: net9.0 only passes.
            manifest["packages"][1] = {"id": "Elsa.Persistence.EFCore.MySql", "frameworks": ["net9.0"]}
            self.assertEqual(frameworks.manifest_frameworks(manifest, REPOSITORY), NET9_10)

    def test_a_narrowing_package_not_on_the_list_fails(self):
        with self.assertRaisesRegex(ValueError, r"Package Elsa.Slack targets \['net9.0'\] but the expected set is \['net9.0', 'net10.0'\]"):
            frameworks.expected_package_frameworks("Elsa.Slack", ["net9.0"], NET9_10)

    def test_an_unexpected_extra_framework_fails(self):
        with self.assertRaisesRegex(ValueError, "Elsa.Slack"):
            frameworks.expected_package_frameworks("Elsa.Slack", ["net8.0", "net9.0", "net10.0"], NET9_10)
        with self.assertRaisesRegex(ValueError, "Elsa.Persistence.EFCore.MySql"):
            frameworks.expected_package_frameworks("Elsa.Persistence.EFCore.MySql", ["net9.0", "net10.0", "net11.0"], NET9_10)

    def test_listed_mysql_packages_pass_with_net9_only_and_carry_the_guard(self):
        mysql = sorted(frameworks.FRAMEWORK_EXCEPTIONS[frozenset(NET9_10)])
        self.assertEqual(len(mysql), 7)
        for package in mysql:
            self.assertEqual(frameworks.expected_package_frameworks(package, ["net9.0"], NET9_10), ("net9.0",))
            self.assertEqual(frameworks.required_guard_assets(package, NET9_10),
                             {f"buildTransitive/net10.0/{package}.targets"})
            self.assertEqual(frameworks.required_guard_assets(package, NET8_10), set())  # 3.10/3.11 ship no guard
            # A listed package that stops narrowing must update the list, not silently pass.
            with self.assertRaises(ValueError):
                frameworks.expected_package_frameworks(package, ["net9.0", "net10.0"], NET9_10)
        self.assertEqual(frameworks.required_guard_assets("Elsa.Slack", NET9_10), set())

    def test_pinned_historical_frameworks_bypass_the_source_read(self):
        with patch.object(frameworks, "source_frameworks_at", side_effect=AssertionError("must not read source")):
            self.assertEqual(frameworks.manifest_frameworks({"source_commit": "a" * 40}, None, NET8_10), NET8_10)
            with self.assertRaises(ValueError):
                frameworks.manifest_frameworks({}, None, ())

    def test_exceptions_are_keyed_by_the_product_set(self):
        # On net8;net9;net10 lines only the five core providers narrow (to net8;net9); Agents/Quartz MySql ship all three.
        self.assertEqual(frameworks.expected_package_frameworks("Elsa.Persistence.EFCore.MySql", ["net8.0", "net9.0"], NET8_10),
                         ("net8.0", "net9.0"))
        self.assertEqual(frameworks.expected_package_frameworks("Elsa.Agents.Persistence.EFCore.MySql", list(NET8_10), NET8_10), NET8_10)
        with self.assertRaises(ValueError):
            frameworks.expected_package_frameworks("Elsa.Persistence.EFCore.MySql", ["net9.0"], NET8_10)
        with self.assertRaises(ValueError):
            frameworks.expected_package_frameworks("Elsa.Agents.Persistence.EFCore.MySql", ["net8.0", "net9.0"], NET8_10)
        with self.assertRaises(ValueError):
            frameworks.expected_package_frameworks("Elsa.Persistence.EFCore.MySql", ["net10.0"], ("net10.0", "net11.0"))

    def test_the_source_commit_is_read_from_the_supplied_root_not_the_script_repository(self):
        write_product_props(self.root, "net9.0;net10.0")
        git = ["git", "-C", str(self.root), "-c", "user.name=t", "-c", "user.email=t@example.invalid"]
        subprocess.run([*git, "init", "-q"], check=True)
        subprocess.run([*git, "add", "."], check=True)
        subprocess.run([*git, "commit", "-qm", "props"], check=True)
        commit = subprocess.check_output([*git, "rev-parse", "HEAD"], text=True).strip()
        manifest = {"source_commit": commit, "packages": [{"id": "Elsa", "frameworks": ["net9.0", "net10.0"]}]}
        with self.assertRaisesRegex(ValueError, "Cannot read"):
            frameworks.manifest_frameworks(manifest, REPOSITORY)  # the tooling checkout lacks this commit
        self.assertEqual(frameworks.manifest_frameworks(manifest, self.root), NET9_10)
        with self.assertRaisesRegex(ValueError, "proven source checkout"):
            frameworks.manifest_frameworks(manifest)

    def test_conditional_target_frameworks_are_rejected(self):
        path = self.root / "Directory.Build.props"
        path.write_text("<Project><TargetFrameworks Condition=\"'$(X)' == ''\">net9.0</TargetFrameworks></Project>")
        with self.assertRaisesRegex(ValueError, "unconditionally"):
            frameworks.props_frameworks(path)
        path.write_text("<Project><PropertyGroup Condition=\"'$(X)' == ''\"><TargetFrameworks>net9.0</TargetFrameworks></PropertyGroup></Project>")
        with self.assertRaisesRegex(ValueError, "unconditionally"):
            frameworks.props_frameworks(path)

    def test_exception_lookup_ignores_framework_order(self):
        reordered = ("net10.0", "net9.0")
        self.assertEqual(frameworks.expected_package_frameworks("Elsa.Persistence.EFCore.MySql", ["net9.0"], reordered), ("net9.0",))
        self.assertEqual(frameworks.required_guard_assets("Elsa.Persistence.EFCore.MySql", reordered),
                         {"buildTransitive/net10.0/Elsa.Persistence.EFCore.MySql.targets"})

    def test_this_checkout_declares_a_consistent_framework_list(self):
        self.assertTrue(frameworks.source_frameworks(REPOSITORY))


if __name__ == "__main__":
    unittest.main()
