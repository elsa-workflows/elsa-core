# Advisory PR reviewers

Live list of automated reviewers for this repository (elsa-core). Agents read it before opening a PR.

Last verified: 2026-10-30

| Reviewer | Status | How to request | Notes |
| --- | --- | --- | --- |
| Greptile (`greptile-apps[bot]`) | live | Automatic when a PR is opened; comment `@greptileai` to review a new head after a push | Advisory; not part of the merge gate (see Rules). Posts a "Confidence Score: N/5" summary and a "Greptile Review" check. Reviews only allow-listed authors; others get "PR author is not in the allowed authors list". |
| CodeRabbit (`coderabbitai[bot]`) | live | Automatic on PRs into `main`; comment `@coderabbitai review` for other base branches or a re-review after a push | Advisory. Skips PRs into other base branches unless requested. Reviews draw on an hourly allowance, so do not request it while its automatic review is pending. |
| GitHub Copilot code review (`copilot-pull-request-reviewer[bot]`) | live | Add reviewer `@copilot`: `gh pr edit <n> --add-reviewer @copilot` (GitHub CLI 2.88 or later) | Advisory. A `@copilot review` comment does not trigger it. Bot-authored PRs need the org policy that lets Copilot review them. |
| Cursor Bugbot (`cursor[bot]`) | live | Mention-only: top-level PR comment `cursor review` (also `@cursor review` or `bugbot run`); comment again after a push to review the new head | Advisory. Enabled on elsa-core; Bugbot coverage is recorded here for this repository. Posts a review whose body starts with `<!-- BUGBOT_REVIEW -->` and names the reviewed commit; first verified on #8598 (review landed about 3 minutes after the comment). Cloud agents also comment as `cursor[bot]`, so identify Bugbot by that review marker. |
| GitHub Code Quality (`github-code-quality[bot]`) | informational | Automatic; cannot be requested | CodeQL code-quality comments. Not an advisory pick and not part of the merge gate. |

## Rules

- Request blocking review with the canonical durable exact-head receipt on the ready PR. The legacy router command is an optional verified adapter only; do not wake paused reviewers. An eligible registered independent reviewer may pick up or replace an unavailable reviewer under the canonical rules. Preserve the exact verdict format, existing merge actor and gates below; new reviewer-only principals cannot merge.

- Greptile reviews automatically when a PR is opened. It is advisory: after a push you may comment `@greptileai` for a fresh review of the new head, but nobody waits for a Greptile score.
- Besides Greptile, request at most one additional advisory reviewer (CodeRabbit, Copilot, or Bugbot on elsa-core) once the PR is open. If your pick reviews automatically on this PR (CodeRabbit does on PRs into `main`), wait for that run instead of requesting it; request it manually only if no run appears, the PR targets another base branch, or you need a re-review after a push.
- If the additional reviewer declines or skips the PR, you may request another eligible reviewer instead.
- The PR author (human or agent) never reviews or approves its own PR. The only exception is Standing self-merge, below.
- Merge gate: except as Standing self-merge, below, allows, the only merge gate is an Elsa 3 Code Review on the PR, posted by an authenticated owner-registered independent Elsa 3 Code Review role holder for this repo (including the incumbent `elsa-workflows-review-bot[bot]` when available), whose body starts with the line `Elsa 3 Code Review: APPROVE + HIGH @ <head sha>` (the full 40-character SHA of the PR's current head commit), plus green CI on that head. The passing review is a real `APPROVE` event, so its GitHub review state is APPROVED. A `REQUEST_CHANGES` verdict, a confidence below `HIGH`, or a SHA other than the current head does not pass.
- Pin the merge to the approved SHA: `gh pr merge <n> --match-head-commit <sha>`, or the merge API (`PUT /repos/{owner}/{repo}/pulls/{n}/merge`) with `sha=<sha>`. Any push after the approval voids it; an eligible independent Code Review role holder must re-confirm with `Elsa 3 Code Review: APPROVE + HIGH @ <new head sha>` before merging.
- PRs into `main` and `release/*` are approve-only for reviewers: registered independent Code Review approves, and the existing lead merges, except as Standing self-merge, below, allows. In this repository reviewers (including `elsa-workflows-review-bot[bot]`) never merge into `main` or `release/*`, even where the org-wide protocol lets it merge after its own approval.
- Review is a loop of at most 6 rounds. If blocking issues remain after the sixth, comment `blocked: review loop exhausted`, add `needs:decision` and escalate to Elsa 3 Lead, who decides or loops in the repo maintainer (@sfmskywalker) when a decision needs him.
- Reply to every bot review thread (Greptile, CodeRabbit, Copilot, Bugbot or the review bot) with `Fixed in <sha>` or `Won't fix: <reason>` before resolving it. Never resolve a thread silently.
- Standing self-merge (Sipke's authorization of Oct 18 2026): Codex and Claude coding agents may merge their own PRs after a clean self-review loop (at most 6 rounds, nothing actionable left, required checks green on the reviewed head). For those PRs the Code Review is optional. Before merging, add the `self-merged` label and post the `Self-merge (standing authorization, Oct 18 2026)` comment that the org-wide protocol linked from [AGENTS.md](../AGENTS.md) describes.
- Greptile, CodeRabbit, Copilot and Bugbot are advisory only. Their findings feed into the Code Review, but none of them is required for merge: there is no Greptile score gate (no 5/5 requirement) and no waive process.
- Update this file whenever a reviewer is added, removed, or changes how it is requested.
