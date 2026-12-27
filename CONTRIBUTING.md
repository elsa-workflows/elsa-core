# Contributing to Elsa

Thank you for your interest in contributing to Elsa.

We value clarity, discipline, and maintainability in our codebase. Well-scoped pull requests and high-quality bug reports help us maintain velocity without sacrificing quality.

Whether you're:
- Reporting a bug
- Proposing a feature
- Submitting a fix
- Improving documentation
- Becoming a maintainer

— your contributions are welcome.

---

## Development Workflow

Elsa follows **Trunk Based Development**.

All changes happen through Pull Requests targeting the `main` branch.

1. Fork the repository and create your branch from `main`.
2. If you've added code that should be tested, add tests.
3. If you've changed APIs, update documentation.
4. Ensure the test suite passes.
5. Open a Pull Request.

### Contribution routing after consolidation

Open new consolidated Core, Extensions, Studio, Apps and Templates issues and pull requests in [elsa-core](https://github.com/elsa-workflows/elsa-core). Identify the affected product and version. Retained 3.8/3.9 maintenance continues through its existing source-repository procedure until an explicitly approved replacement is verified; consolidation does not end that support or move its publisher automatically.

The [source cutoff](docs/integration-program/source-cutoff.md) records the accepted inputs and its actual-main activation condition. For existing donor contributions, consult the [source contribution handoff and register](docs/integration-program/source-contributor-handoff.md). Reuse a matching Core continuation when one exists. When scheduling new continuation work, link the original issue/PR and preserve its author attribution; an open historical source item is not automatically an active Core task.

### Product ownership and local checks

All five products share this repository. Core, Extensions, Studio and Apps build through root `Elsa.sln`. Templates has its independent `templates/Elsa.Templates.slnx` product solution and root `Elsa.Templates.slnf`; its entries in `Elsa.sln` are navigation only. Keep code, tests and documentation in the owning product's directories. Core, Extensions and Studio use `src/`, `test/` and `docs/`; Apps uses `src/`, `scripts/tests/` and `docs/`; Templates uses `src/`, `test/` and `docs/` within its product root. Shared build scripts, central package policy and solution filters remain at the repository root. Cross-product references use public contracts; moving a file does not change its package or activity identity.

Run commands from the repository root. Start with the owning project and test project, then use the relevant root filter or full solution when the change crosses boundaries:

```bash
dotnet build Elsa.Core.slnf
dotnet build Elsa.Extensions.slnf
dotnet build Elsa.Studio.slnf
dotnet build Elsa.Apps.slnf
dotnet build Elsa.Templates.slnf
dotnet test core/test/unit/Elsa.Workflows.Core.UnitTests/Elsa.Workflows.Core.UnitTests.csproj
```

The Core filter excludes the cross-product `Elsa.Secrets.DefaultHost.IntegrationTests` fixture; it remains in the full solution. These filters include required project references; they are development selections, not isolated package-consumer or publication proof. See [Core](core/docs/README.md), [Extensions](extensions/docs/README.md) and [Studio](studio/docs/README.md) for product entrypoints, and [the package proof](docs/integration-program/consolidated-package-proof.md) for artifact checks. Studio browser bundles require the documented Node build before their .NET hosts.

Ordinary independent product releases must not bump or republish unrelated products. The dated [first aligned 3.10 baseline and publisher-cutover ADR](docs/adr/2026-09-28-lockstep-consolidated-release-and-publisher-cutover.md) remains an operational handoff under [#8741](https://github.com/elsa-workflows/elsa-core/issues/8741); it does not make every future product release lockstep. A directory move or successful local build does not authorize publication or source-repository archival. Keep existing source issue/PR attribution and link any reviewed adoption to its original contribution.

Apps is a released Elsa 3.9.0 package consumer with nine net10.0 projects, its own scoped package policy and no Core NuGet package outputs. See [Apps](apps/README.md) for local build/image commands and the [source import register](docs/integration-program/apps-source-import.md) for original contributions. The imported source publisher remains inert; the Apps PR suites validate local images without registry writes. Existing source publication and retirement ownership remain separate.

Templates retains the independent `Elsa.Templates` 3.9.0 pack identity and version, outside root NUKE/global packing. Its embedded starter projects are package data, not root solution build members. See [Templates](templates/docs/README.md) for pack/install/generate/build commands and the [source import register](docs/integration-program/templates-source-import.md) for provenance and contribution attribution.

### CI and release workflows

[PR checks](.github/workflows/pr.yml) runs the .NET solution build through NUKE and selects additional suites from the complete Git diff using [the suite path filters](scripts/ci/pr-paths.json). Update those filters when a suite takes on new inputs. Changes to the workflow or filters exercise all eligible PR suites. The package and migration proofs (`nightly` in the filters) run every night on `main`; a pull request runs them only when it changes the proof itself. A failed nightly run files the issue `Nightly proofs fail on main`. On pushes to `main`, only the package publication checks and Docker smoke tests are eligible, and both still use their input paths.

Maintainers can run an individual suite from **Actions → PR checks → Run workflow**. The `persisted-upgrade` suite suspends workflows using released 3.8.4 and 3.9.0 packages and resumes and verifies them using released 3.10.2 packages across .NET 8, 9, and 10. The checked-in fixture uses public NuGet packages pinned to their source commits.

Package candidates, package promotion, Community image publication, and React Studio Preview releases have their own workflow entry points and release approvals. The repository wiki is updated through ordinary documentation pull requests.

### Architecture Decision Records

Records live in `docs/adr/`. Name a new one `YYYY-MM-DD-slug.md` and give it a `# ` heading with the title
alone — no numeric prefix. The older `NNNN-` records stay as they are; do not renumber them, and do not
continue the sequence. Sequential numbering had no reservation step, so two branches in flight always
picked the same number and one of them had to be renumbered on merge.

`docs/adr/toc.md` is generated. After adding or retitling a record, run:

```bash
scripts/adr/generate-toc.sh
```

and commit the result. CI runs `scripts/adr/generate-toc.sh --check` and fails a pull request whose index
is out of date, so the index is never hand-edited.

---

## Pull Requests

We aim for PRs that are easy to review, easy to reason about, and safe to merge.

### 1) One PR = One Concern

Keep PRs focused on a single logical change:

- ✅ Bug fix
- ✅ Refactor (no behavior change)
- ✅ Formatting
- ✅ Dependency update
- ✅ Documentation change
- ❌ Mixing unrelated cleanups with functional changes

**Why:** Mixed concerns increase cognitive load, slow reviews, and increase merge risk.

If you notice cleanup opportunities while fixing a bug:
- Prefer a follow-up PR titled `refactor: ...` or `chore: ...`
- Or keep cleanup strictly limited to what is required for the fix

PRs that mix unrelated concerns may be asked to split before review continues.

---

### 2) Make Reviews Fast

A good PR includes:

- A clear problem statement
- Expected behavior
- Steps to reproduce (if applicable)
- Steps to verify the change
- Screenshots or video for UI changes (if applicable)

The easier your PR is to review, the faster it can be merged.

---

### 3) Prefer Small PRs

Smaller PRs are:
- Easier to review
- Less risky to merge
- More likely to receive timely feedback

If a change is large, consider splitting it into incremental PRs.

---

## Reporting Bugs

We use GitHub Issues to track bugs and feature requests.

When reporting a bug, please include:

- A clear summary
- Steps to reproduce
- Expected behavior
- Actual behavior
- Relevant logs or screenshots
- Sample code (if applicable)

Thorough bug reports significantly increase the chance of a fast and accurate resolution.

---

## Feature Requests & Prioritization

Elsa Workflows is an open source project, and as such, not all feature requests can be implemented immediately or on demand.

Feature development is prioritized based on a combination of the following factors:

### 1. Project Vision & Roadmap

Some features align closely with the long-term direction of Elsa and are prioritized accordingly.

### 2. Real-World Demand

Features that are backed by concrete use cases, especially in production environments, are more likely to be prioritized.

If a feature is important for your scenario, providing context about how you plan to use it is extremely helpful.

### 3. Community Contributions

Contributions from the community are strongly encouraged.

If you are able to propose a design or submit a pull request, it can significantly accelerate progress. Maintainers are happy to collaborate and review contributions.

### 4. Available Time & Maintainer Bandwidth

Elsa is actively maintained, but development capacity is limited. As a result, some features may take time to be implemented.

### 5. Sponsored / Paid Work

Organizations that require specific features or timelines can engage through commercial support.

This allows dedicated time to be allocated to specific work items and can accelerate development significantly.

---

### What This Means in Practice

- There are no guaranteed timelines for feature requests
- Some features may remain open until one of the above factors changes
- The best way to move a feature forward is to:
  - Contribute a proposal or implementation
  - Provide a strong real-world use case
  - Sponsor or fund the work

---

We appreciate all feature requests and feedback — they help shape the direction of Elsa Workflows.

---

## License

By contributing, you agree that your contributions will be licensed under the project's MIT License.
