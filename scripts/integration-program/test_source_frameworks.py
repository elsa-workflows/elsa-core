from pathlib import Path
import tempfile
import unittest

import source_frameworks as frameworks

REPOSITORY = Path(__file__).resolve().parents[2]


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

    def test_manifest_frameworks_come_from_the_evaluated_core_package_row(self):
        manifest = {"packages": [{"id": "Elsa.Slack", "frameworks": ["net9.0"]},
                                 {"id": "Elsa", "frameworks": ["net9.0", "net10.0"]}]}
        self.assertEqual(frameworks.manifest_frameworks(manifest), ("net9.0", "net10.0"))
        with self.assertRaises(ValueError):
            frameworks.manifest_frameworks({"packages": [{"id": "Elsa.Slack", "frameworks": ["net9.0"]}]})

    def test_a_package_that_differs_from_the_product_default_defines_its_own_expectation(self):
        # The MySQL providers ship lib/net9.0 only (plus a buildTransitive/net10.0 guard). Their evaluated row says
        # net9.0, so the per-package lib coverage check needs no MySQL special case, while the product list stays net9;net10.
        manifest = {"packages": [{"id": "Elsa", "frameworks": ["net9.0", "net10.0"]},
                                 {"id": "Elsa.Persistence.EFCore.MySql", "frameworks": ["net9.0"]}]}
        by_id = {row["id"]: row for row in manifest["packages"]}
        self.assertEqual(frameworks.manifest_frameworks(manifest), ("net9.0", "net10.0"))
        self.assertEqual(by_id["Elsa.Persistence.EFCore.MySql"]["frameworks"], ["net9.0"])

    def test_this_checkout_declares_a_consistent_framework_list(self):
        self.assertTrue(frameworks.source_frameworks(REPOSITORY))


if __name__ == "__main__":
    unittest.main()
