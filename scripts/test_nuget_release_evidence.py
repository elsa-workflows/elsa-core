import hashlib
import io
import json
import os
import re
import shutil
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import urllib.error
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import nuget_release_evidence as evidence


def archive(entries):
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, "w") as output:
        for name, data in entries.items():
            output.writestr(name, data)
    return stream.getvalue()


class ReleaseEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.version = "3.10.3"
        self.package = self.root / "Elsa.3.10.3.nupkg"
        self.original = archive({"Elsa.nuspec": b"package", "lib/Elsa.dll": b"assembly"})
        self.signed = archive({"Elsa.nuspec": b"package", "lib/Elsa.dll": b"assembly", ".signature.p7s": b"marker"})
        self.package.write_bytes(self.original)
        self.bom = json.dumps({"bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": {
            "component": {"name": "Elsa", "version": self.version, "hashes": [{"alg": "SHA-256", "content": evidence.sha(self.original)}]},
            "properties": [{"name": "elsa:target-framework", "value": "net10.0"}]}}).encode()
        self.row = {"id": "Elsa", "nupkg": self.package.name, "candidate_sha256": evidence.sha(self.original),
                    "frameworks": {"net10.0": {"path": "boms/Elsa/net10.0.cdx.json", "sha256": evidence.sha(self.bom)}}}
        self.index = dict(schema=1, version=self.version, producer_run=123, producer_attempt=1,
                          source_commit="f" * 40, tooling_commit="e" * 40, packages=[self.row])

    def readback(self, published, excluded=()):
        def get(url):
            return self.original if url.startswith(evidence.FEEDS["feedz"]) else published
        with patch.object(evidence, "download", side_effect=get), patch.object(evidence, "verify_nuget_signature") as verify:
            result = evidence.readback(self.row, version=self.version, excluded=excluded, stage=self.root, fingerprints=["f" * 64])
        return result, verify.call_count

    def test_signed_registry_copy_and_excluded_target(self):
        result, signatures = self.readback(self.signed)
        self.assertEqual(signatures, 1)
        self.assertNotEqual(result["feeds"]["feedz"]["sha256"], result["feeds"]["nuget"]["sha256"])
        result, signatures = self.readback(self.signed, {"elsa"})
        self.assertEqual(signatures, 0)
        self.assertEqual(set(result["feeds"]), {"feedz"})

    def test_reject_changed_payload_even_when_signature_check_passes(self):
        with self.assertRaisesRegex(ValueError, "payload differs"):
            self.readback(archive({"Elsa.nuspec": b"package", ".signature.p7s": b"marker"}))

    def test_nuget_signer_and_content_hash_must_both_match(self):
        import base64
        content_hash = base64.b64encode(hashlib.sha512(self.original).digest()).decode()
        output = f"Content hash: {content_hash}\nSignature type: Repository\nService index: https://api.nuget.org/v3/index.json"
        for invalid in (output.replace(content_hash, "wrong"), output.replace("Repository", "Author"),
                        output.replace("nuget.org", "example.com")):
            with self.subTest(invalid=invalid), patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 0, stdout=invalid)):
                with self.assertRaises(ValueError):
                    evidence.verify_nuget_signature(self.package, ["f" * 64], self.original)

    def test_wrong_registry_certificate_fingerprint_is_rejected_by_nuget(self):
        expected = "c" * 64
        def check(args, **kwargs):
            self.assertEqual(args[args.index("--certificate-fingerprint") + 1], expected)
            raise subprocess.CalledProcessError(1, args)
        with patch.object(subprocess, "run", side_effect=check):
            with self.assertRaises(subprocess.CalledProcessError):
                evidence.verify_nuget_signature(self.package, [expected], self.original)

    def test_producer_verification_requires_the_bom_to_identify_the_framework_and_browser_inventory(self):
        with self.assertRaisesRegex(ValueError, "target framework"):
            evidence.check_bom(self.bom, self.row, self.version, "net8.0")
        self.row.update(browser_build_inputs=[], symbols={"name": "Elsa.snupkg", "sha256": "a"*64})
        source = {"id": self.row["id"], "frameworks": ["net10.0"], "project": "Elsa/Elsa.csproj",
                  "nupkg_sha256": self.row["candidate_sha256"], "snupkg": "Elsa.snupkg", "snupkg_sha256": "a"*64,
                  "browser_assets": [{"package_path":"staticwebassets/library.js", "sha256":"b"*64}]}
        with self.assertRaisesRegex(ValueError, "Missing browser build inventory"):
            evidence.check_coverage(self.index, [source], lambda path: self.bom, None, self.root)

    def test_incomplete_bom_rejects_removed_files_and_restore_components(self):
        bom = json.loads(self.bom)
        with self.assertRaisesRegex(ValueError, "exact shipped files"):
            evidence.check_packed_files(bom, {"lib/Elsa.dll": "a"*64}, {}, {})
        restore = {"targets": {"net10.0": {"Library/1.0": {}}}, "project": {"frameworks": {"net10.0": {}}}}
        with self.assertRaisesRegex(ValueError, "exact producer restore"):
            evidence.check_restored_graph(bom, restore, "net10.0", [])

    def test_clean_sample_uses_eligible_registry_and_framework(self):
        def record(identifier, feeds):
            return {"id": identifier, "feeds": dict.fromkeys(feeds), "frameworks": {"net8.0": None}}
        packages = [record("Elsa", ["feedz"]), record("Elsa.Other", ["feedz", "nuget"])]
        self.assertEqual(evidence.select_sample({"packages": packages}), {"id": "Elsa.Other", "framework": "net8.0"})
        with self.assertRaisesRegex(ValueError, "both feeds"):
            evidence.select_sample({"packages": packages[:1]})

    def test_candidate_signing_recovery_requires_the_original_sealed_subject(self):
        from dataclasses import replace
        pin = evidence.candidates.load_pin("3.10.2")
        (self.root / "run.json").write_text(json.dumps({"head_sha": "e" * 40, "run_attempt": 1}))
        (self.root / "candidate.zip").write_bytes(archive({"verified-artifacts.json": b"{}"}))
        evidence.candidates.require_producer_attestation(pin, self.root)
        pin = replace(pin, version=self.version, artifact_id=pin.artifact_id + 1,
                      predates_index_attestation=False)
        (self.root / "run.json").write_text(json.dumps({"head_sha": self.index["tooling_commit"], "run_attempt": 1}))
        subject = json.dumps(self.index).encode()
        (self.root / "candidate.zip").write_bytes(archive({"release-evidence/candidate-index.json": subject}))
        def check(path, signer, sha):
            self.assertEqual((path.read_bytes(), signer, sha), (subject, evidence.PRODUCER, self.index["tooling_commit"]))
        with patch.object(evidence, "verify_attestation", side_effect=subprocess.CalledProcessError(1, "unsigned")):
            with self.assertRaises(subprocess.CalledProcessError):
                evidence.candidates.require_producer_attestation(pin, self.root)
        with patch.object(evidence, "verify_attestation", side_effect=check):
            evidence.candidates.require_producer_attestation(pin, self.root)

    def make_release(self):
        signed_index = self.root / evidence.INDEX
        bundle = self.root / evidence.BUNDLE
        bundle.write_bytes(archive({evidence.CANDIDATE: json.dumps(self.index),
                                    "boms/Elsa/net10.0.cdx.json": self.bom}))
        row = dict(self.row, feeds={"nuget": {"sha256": evidence.sha(self.signed)}})
        signed_index.write_text(json.dumps(dict(self.index, packages=[row], sbom_bundle={"sha256": evidence.sha(bundle.read_bytes())})))
        self.package.write_bytes(self.signed)
        return signed_index, bundle

    def test_release_asset_retry_and_conflicting_existing_bytes(self):
        import yaml
        workflow = Path(__file__).resolve().parents[1] / ".github/workflows/packages.yml"
        script = yaml.safe_load(workflow.read_text())["jobs"]["attach_release_evidence"]["steps"][-1]["run"]
        local = self.root / "evidence"
        remote = self.root / "release"
        binary = self.root / "bin"
        for directory in (local, remote, binary):
            directory.mkdir()
        bundle = local / evidence.BUNDLE
        index = local / evidence.INDEX
        bundle.write_bytes(b"original bundle")
        index.write_text(json.dumps({"sbom_bundle": {"sha256": evidence.sha(bundle.read_bytes())}}))
        shutil.copyfile(bundle, remote / bundle.name)
        gh = binary / "gh"
        gh.write_text("""#!/usr/bin/env python3
import json, os, shutil, sys
from pathlib import Path
release = Path(os.environ["RELEASE"])
args = sys.argv[1:]
def asset(f):
    return {"name": f.name, "id": 17, "state": "starter" if f.stat().st_size == 0 else "uploaded", "size": f.stat().st_size}
if args[:3] == ["api", "--method", "DELETE"]:
    (release / "nuget-release-index.json").unlink()
elif args[0] == "api" and "/releases/assets/" in args[1]:
    print(json.dumps(asset(release / "nuget-release-index.json")))
elif args[0] == "api" and "/commits/" in args[1]:
    print(os.environ["SOURCE"])
elif args[0] == "api":
    print(json.dumps(dict(tag_name=os.environ["VERSION"], draft=False, prerelease=False,
                          assets=[asset(f) for f in release.iterdir()])))
elif args[:2] == ["release", "download"]:
    sys.stdout.buffer.write((release / args[args.index("--pattern")+1]).read_bytes())
elif args[:2] == ["release", "upload"]:
    for name in args[args.index("--repo")+2:]:
        with (release / name).open("xb") as out:
            out.write(Path(name).read_bytes())
else:
    sys.exit(1)
""")
        curl = binary / "curl"
        curl.write_text('#!/bin/bash\nurl="${!#}"\ncat "$RELEASE/${url##*/}"\n')
        for executable in (gh, curl):
            executable.chmod(0o755)
        env = dict(os.environ, PATH=str(binary) + os.pathsep + os.environ["PATH"],
                   RUNNER_TEMP=str(self.root), RELEASE=str(remote), SOURCE="f" * 40, VERSION=self.version,
                   INDEX_DIGEST="sha256:" + evidence.sha(index.read_bytes()), GITHUB_REPOSITORY=evidence.REPO)
        (remote / index.name).touch()  # Empty GitHub starter left by an interrupted upload.
        for _ in range(2):
            result = subprocess.run(["bash", "-c", script], env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertEqual(index.read_bytes(), (remote / index.name).read_bytes())
        (remote / index.name).unlink()
        (remote / bundle.name).write_bytes(b"conflicting upload")
        self.assertNotEqual(subprocess.run(["bash", "-c", script], env=env, capture_output=True).returncode, 0)
        self.assertFalse((remote / index.name).exists())
        self.assertEqual((remote / bundle.name).read_bytes(), b"conflicting upload")

    def test_consumer_requires_correct_release_and_producer_signers(self):
        signed_index, bundle = self.make_release()
        with patch.object(evidence.subprocess, "run") as run:
            evidence.verify(self.version, "Elsa", "net10.0", "nuget", self.package, signed_index, bundle)
        commands = [c.args[0] for c in run.call_args_list]
        self.assertIn(evidence.SIGNER, commands[0])
        self.assertIn(evidence.PRODUCER, commands[1])
        self.assertIn(self.index["tooling_commit"], commands[1])
        self.assertTrue(all("--deny-self-hosted-runners" in c and "refs/heads/main" in c for c in commands))
        signer_fail = subprocess.CalledProcessError(1, "wrong release signer")
        for results in ([signer_fail, signer_fail],
                        [None, subprocess.CalledProcessError(1, "wrong producer signer")]):
            with self.subTest(results=results), patch.object(evidence.subprocess, "run", side_effect=results):
                with self.assertRaises(subprocess.CalledProcessError):
                    evidence.verify(self.version, "Elsa", "net10.0", "nuget", self.package, signed_index, bundle)

    def test_wrong_framework_package_or_incomplete_bundle_fails(self):
        signed_index, bundle = self.make_release()
        with patch.object(evidence, "verify_attestation"):
            with self.assertRaisesRegex(ValueError, "Framework"):
                evidence.verify(self.version, "Elsa", "net8.0", "nuget", self.package, signed_index, bundle)
            self.package.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "feed artifact"):
                evidence.verify(self.version, "Elsa", "net10.0", "nuget", self.package, signed_index, bundle)
            bundle.write_bytes(b"incomplete")
            with self.assertRaisesRegex(ValueError, "SBOM bundle"):
                evidence.verify(self.version, "Elsa", "net10.0", "nuget", self.package, signed_index, bundle)

    def http_error(self, url, code=404):
        return urllib.error.HTTPError(url, code, "The specified blob does not exist.", {}, io.BytesIO())

    def test_retry_schedule_is_long_only_for_nuget_org_nupkgs(self):
        nuget = f"{evidence.FEEDS['nuget']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        delays = evidence.retry_delays(nuget)
        self.assertEqual(sum(delays), evidence.NUGET_INDEXING_SECONDS)
        self.assertLessEqual(max(delays), evidence.NUGET_INDEXING_CAP_SECONDS)
        self.assertGreaterEqual(max(delays), 30)
        self.assertEqual(delays[:6], (1, 2, 4, 8, 16, 32))
        self.assertEqual(evidence.retry_delays(f"{evidence.FEEDS['feedz']}/elsa/3.11.0/elsa.3.11.0.nupkg"),
                         evidence.SHORT_RETRY_DELAYS)
        self.assertEqual(evidence.retry_delays(evidence.CERTIFICATES), evidence.SHORT_RETRY_DELAYS)

    def test_nuget_org_nupkg_404s_wait_then_succeed_without_sleeping(self):
        url = f"{evidence.FEEDS['nuget']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        slept = []
        responses = [self.http_error(url)] * 3 + [io.BytesIO(b"nupkg")]
        with patch.object(evidence.urllib.request, "urlopen", side_effect=responses) as opener, \
                patch.object(sys, "stderr", io.StringIO()):
            self.assertEqual(evidence.download(url, sleep=slept.append), b"nupkg")
        self.assertEqual(opener.call_count, 4)
        self.assertEqual(slept, [1, 2, 4])

    def test_feedz_404_and_non_retryable_errors_fail_quickly(self):
        feedz = f"{evidence.FEEDS['feedz']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        nuget = f"{evidence.FEEDS['nuget']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        slept = []
        with patch.object(evidence.urllib.request, "urlopen", side_effect=self.http_error(feedz)) as opener, \
                patch.object(sys, "stderr", io.StringIO()):
            with self.assertRaises(TimeoutError) as expired:
                evidence.download(feedz, sleep=slept.append)
        self.assertIn(feedz, str(expired.exception))
        self.assertEqual(slept, list(evidence.SHORT_RETRY_DELAYS))
        self.assertEqual(opener.call_count, len(evidence.SHORT_RETRY_DELAYS) + 1)
        slept.clear()
        with patch.object(evidence.urllib.request, "urlopen", side_effect=self.http_error(nuget, 403)) as opener:
            with self.assertRaises(urllib.error.HTTPError) as forbidden:
                evidence.download(nuget, sleep=slept.append)
        self.assertEqual(forbidden.exception.code, 403)
        self.assertEqual(opener.call_count, 1)
        self.assertEqual(slept, [])

    def test_final_attempt_non_retryable_error_is_raised_as_is(self):
        url = f"{evidence.FEEDS['feedz']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        slept = []
        responses = [self.http_error(url)] * 3 + [self.http_error(url, 403)]
        with patch.object(evidence.urllib.request, "urlopen", side_effect=responses) as opener, \
                patch.object(sys, "stderr", io.StringIO()):
            with self.assertRaises(urllib.error.HTTPError) as forbidden:
                evidence.download(url, sleep=slept.append)
        self.assertEqual(forbidden.exception.code, 403)
        self.assertNotIsInstance(forbidden.exception, TimeoutError)
        self.assertEqual(slept, list(evidence.SHORT_RETRY_DELAYS))
        self.assertEqual(opener.call_count, 4)

    def test_nuget_org_nupkg_404_names_the_url_when_the_wait_expires(self):
        url = f"{evidence.FEEDS['nuget']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        slept = []
        with patch.object(evidence.urllib.request, "urlopen", side_effect=self.http_error(url)) as opener, \
                patch.object(sys, "stderr", io.StringIO()):
            with self.assertRaises(TimeoutError) as expired:
                evidence.download(url, sleep=slept.append)
        self.assertIn(url, str(expired.exception))
        self.assertEqual(tuple(slept), evidence.retry_delays(url))
        self.assertEqual(opener.call_count, len(slept) + 1)

    def test_indexing_wait_counts_request_time_against_the_deadline(self):
        url = f"{evidence.FEEDS['nuget']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        now = [0]
        slept = []

        def opener(request_url, timeout=40):
            now[0] += timeout
            raise TimeoutError("timed out")

        def sleeper(seconds):
            slept.append(seconds)
            now[0] += seconds

        with patch.object(evidence.urllib.request, "urlopen", side_effect=opener), \
                patch.object(sys, "stderr", io.StringIO()):
            with self.assertRaises(TimeoutError) as expired:
                evidence.download(url, sleep=sleeper, clock=lambda: now[0])
        self.assertIn(url, str(expired.exception))
        self.assertLessEqual(now[0], evidence.NUGET_INDEXING_SECONDS + 40)
        self.assertLess(sum(slept), evidence.NUGET_INDEXING_SECONDS)

    def test_feedz_keeps_four_attempts_when_elapsed_time_exceeds_the_sleep_budget(self):
        url = f"{evidence.FEEDS['feedz']}/elsa/3.11.0/elsa.3.11.0.nupkg"
        now = [0]
        slept = []

        def opener(request_url, timeout=40):
            now[0] += timeout
            raise self.http_error(url)

        def sleeper(seconds):
            slept.append(seconds)
            now[0] += seconds

        with patch.object(evidence.urllib.request, "urlopen", side_effect=opener) as mocked, \
                patch.object(sys, "stderr", io.StringIO()):
            with self.assertRaises(TimeoutError) as expired:
                evidence.download(url, sleep=sleeper, clock=lambda: now[0])
        self.assertIn(url, str(expired.exception))
        self.assertEqual(mocked.call_count, 4)
        self.assertEqual(slept, list(evidence.SHORT_RETRY_DELAYS))
        self.assertGreater(now[0], sum(evidence.SHORT_RETRY_DELAYS))

    def test_evidence_jobs_live_in_packages_yml_and_the_separate_workflow_is_gone(self):
        root = Path(__file__).resolve().parents[1]
        self.assertFalse((root / ".github/workflows/nuget-release-evidence.yml").exists())
        import yaml
        jobs = yaml.safe_load((root / ".github/workflows/packages.yml").read_text())["jobs"]
        self.assertEqual(
            ["validate_publication_selection", "require_main_dispatch", "publish_candidate_feedz", "publish_candidate_nuget"],
            jobs["select_release_evidence"]["needs"],
        )
        select_if = jobs["select_release_evidence"]["if"]
        self.assertIn("always()", select_if)
        self.assertIn("github.ref == 'refs/heads/main'", select_if)
        self.assertNotIn("github.event_name == 'release'", select_if)
        self.assertIn("needs.publish_candidate_nuget.result == 'success'", select_if)
        self.assertNotIn("needs.publish_candidate_feedz.result == 'success'", select_if)
        self.assertIn("inputs.verify_release_evidence_version != ''", select_if)
        self.assertNotIn("outputs.sha", select_if)
        self.assertNotIn("sha", jobs["select_release_evidence"].get("outputs") or {})
        self.assertEqual({"contents": "read"}, jobs["select_release_evidence"]["permissions"])
        self.assertEqual({"actions": "read", "contents": "read", "attestations": "read"},
                         jobs["build_release_evidence"]["permissions"])
        self.assertEqual({"contents": "read", "id-token": "write", "attestations": "write"},
                         jobs["attest_release_evidence"]["permissions"])
        self.assertEqual({"contents": "write"}, jobs["attach_release_evidence"]["permissions"])
        self.assertEqual({"contents": "read", "attestations": "read"},
                         jobs["consume_release_evidence"]["permissions"])
        # Publish jobs keep their names, environments and nuget.org Trusted Publishing permissions.
        self.assertEqual("feedz-publish", jobs["publish_candidate_feedz"]["environment"])
        self.assertEqual("nuget-org", jobs["publish_candidate_nuget"]["environment"])
        self.assertEqual("write", jobs["publish_candidate_nuget"]["permissions"]["id-token"])
        self.assertGreaterEqual(
            jobs["build_release_evidence"]["timeout-minutes"] * 60,
            evidence.NUGET_INDEXING_SECONDS + 50 * 60,
        )
        # Verify-only (publish jobs skipped) must still run the evidence chain; a failed or
        # cancelled upstream job must not. !cancelled() disables GitHub's implicit success().
        self.assertEqual("select_release_evidence", jobs["build_release_evidence"]["needs"])
        self.assertEqual(["select_release_evidence", "build_release_evidence"],
                         jobs["attest_release_evidence"]["needs"])
        self.assertEqual(["select_release_evidence", "build_release_evidence", "attest_release_evidence"],
                         jobs["attach_release_evidence"]["needs"])
        self.assertEqual(["select_release_evidence", "attach_release_evidence"],
                         jobs["consume_release_evidence"]["needs"])
        for name, required in (
            ("build_release_evidence",
             ("!cancelled()", "needs.select_release_evidence.result == 'success'",
              "needs.select_release_evidence.outputs.version != ''")),
            ("attest_release_evidence",
             ("!cancelled()", "needs.build_release_evidence.result == 'success'",
              "needs.build_release_evidence.outputs.digest != ''",
              "needs.select_release_evidence.outputs.release == 'true'")),
            ("attach_release_evidence",
             ("!cancelled()", "needs.attest_release_evidence.result == 'success'",
              "needs.select_release_evidence.outputs.release == 'true'")),
            ("consume_release_evidence",
             ("!cancelled()", "needs.attach_release_evidence.result == 'success'",
              "needs.select_release_evidence.outputs.release == 'true'")),
        ):
            expression = jobs[name]["if"]
            self.assertNotIn("always()", expression, name)
            for token in required:
                self.assertIn(token, expression, name)
        skipped_publish = {"select_release_evidence": "success", "build_release_evidence": "success",
                           "attest_release_evidence": "success", "attach_release_evidence": "success"}
        outputs = {"select_release_evidence": {"version": "3.11.0", "release": "true"},
                   "build_release_evidence": {"digest": "sha256:abc"}}
        self.assertTrue(self.evidence_job_runs(jobs, "build_release_evidence", skipped_publish, outputs))
        self.assertTrue(self.evidence_job_runs(jobs, "attest_release_evidence", skipped_publish, outputs))
        self.assertTrue(self.evidence_job_runs(jobs, "attach_release_evidence", skipped_publish, outputs))
        self.assertTrue(self.evidence_job_runs(jobs, "consume_release_evidence", skipped_publish, outputs))
        self.assertFalse(self.evidence_job_runs(
            jobs, "build_release_evidence", {"select_release_evidence": "failure"}, outputs))
        self.assertFalse(self.evidence_job_runs(
            jobs, "build_release_evidence", {"select_release_evidence": "success"}, outputs, cancelled=True))
        self.assertFalse(self.evidence_job_runs(
            jobs, "attest_release_evidence",
            {"select_release_evidence": "success", "build_release_evidence": "failure"}, outputs))
        self.assertFalse(self.evidence_job_runs(
            jobs, "attach_release_evidence",
            {**skipped_publish, "attest_release_evidence": "skipped"}, outputs))
        self.assertTrue(self.select_evidence_runs(
            jobs, nuget="success", feedz="skipped", verify=""))
        self.assertFalse(self.select_evidence_runs(
            jobs, nuget="skipped", feedz="success", verify=""))
        self.assertFalse(self.select_evidence_runs(
            jobs, nuget="failure", feedz="success", verify=""))
        self.assertTrue(self.select_evidence_runs(
            jobs, nuget="skipped", feedz="skipped", verify="3.11.0"))

    def select_evidence_runs(self, jobs, nuget, feedz, verify, cancelled=False):
        condition = jobs["select_release_evidence"]["if"].strip()
        expression = condition[3:-2].strip() if condition.startswith("${{") else condition
        python = re.sub(r"needs\.([a-z_]+)\.result", r"results.get('\1', 'success')", expression)
        python = python.replace("!cancelled()", "(not cancelled)").replace("&&", " and ").replace("||", " or ")
        python = python.replace("github.repository", "repository")
        python = python.replace("github.ref", "ref")
        python = python.replace("github.event_name", "event")
        python = python.replace("inputs.verify_release_evidence_version", "verify")
        python = python.replace("always()", "True")
        results = {"publish_candidate_nuget": nuget, "publish_candidate_feedz": feedz,
                   "validate_publication_selection": "success"}
        return eval(python, {"__builtins__": {}}, {
            "results": results, "cancelled": cancelled, "verify": verify,
            "repository": "elsa-workflows/elsa-core", "ref": "refs/heads/main",
            "event": "workflow_dispatch",
        })

    def evidence_job_runs(self, jobs, job, results, outputs, cancelled=False):
        condition = jobs[job]["if"].strip()
        expression = condition[3:-2].strip() if condition.startswith("${{") else condition
        needs = jobs[job]["needs"]
        needs = [needs] if isinstance(needs, str) else needs
        has_status = any(name in expression for name in ("cancelled()", "always()", "failure()", "success()"))
        if not has_status and any(results.get(name, "success") != "success" for name in needs):
            return False
        python = re.sub(r"needs\.([a-z_]+)\.outputs\.([a-z_]+)", r"outputs.get('\1', {}).get('\2', '')", expression)
        python = re.sub(r"needs\.([a-z_]+)\.result", r"results.get('\1', 'success')", python)
        python = python.replace("!cancelled()", "(not cancelled)").replace("&&", " and ").replace("||", " or ")
        return eval(python, {"__builtins__": {}},
                    {"results": results, "outputs": outputs, "cancelled": cancelled})



if __name__ == "__main__":
    unittest.main()
