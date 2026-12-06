# CLAUDE.md

Claude Code loads this file on top of the owner's global instructions. `AGENTS.md` remains the contributor guide for
architecture, commands and safety rules; this file only adjusts how agent sessions run in this repository. Where the
two sets of instructions disagree, this file wins for this repository.

## Merging

This replaces the global rule "Never merge a PR or enable auto-merge" for this repository only.

- A PR session merges its own PR once it meets the global "Marking it ready" bar: every check on the head commit has
  passed, all review feedback is fixed or answered, the PR is marked ready, and the review summary comment is posted.
- Merge with a merge commit (`gh pr merge <number> --merge`). Never enable auto-merge, and never merge a PR with a
  failing or pending check or an unanswered review thread.
- The three-round limit still applies: if findings still need code changes after three pushed rounds, leave the PR as
  a draft and report instead of merging.
- After merging, send the coordinator a last report (the merged PR URL and any follow-ups or unverified points), tell
  it that it can continue with the next task, and archive yourself.

## Decisions

When a session needs a decision from the owner, it does not ask in its own thread. It sends the question to the
coordinator session that started it, which asks the owner and relays the answer. Work that the decision does not block
carries on meanwhile.
