# 0010: Deploy narrow, low-risk security patches to prod without approval

Status: accepted (not yet implemented)

## Context
Every prod release waits for my approval. That is good practice, but it also means a known, fixable vulnerability stays in prod until I get to it, while attackers move faster than they used to.

Change management usually has a place for this: a pre-approved "standard change". The rule is approved once, instead of each instance. The safety that the approval gave has to come from somewhere else, and now can: required Trivy and CodeQL checks, browser smoke tests, automatic rollback and a notification for every release.

## Decision
A release may reach prod without approval only if **plain pipeline rules**, not a person's or an AI's judgment, show that it qualifies.

Two kinds of change qualify:

- **Rebuild only.** When the image running in prod has a high or critical vulnerability with a fix available, the pipeline rebuilds the *same commit*. The Dockerfile installs Ubuntu's security fixes during the build, so no file in the repository changes. These ship with no waiting period.
- **Patch-level NuGet updates** from Dependabot that change only version numbers in project files. Including them is worth it for a project this small, where each one is easy to undo.

Everything else still needs my approval, including minor and major updates, GitHub Actions updates (they change workflow files), any change to application code, Bicep, workflows or the Dockerfile, and anything written by an AI agent.

A qualifying release must:
1. pass the tests, and pass the Trivy gate on the exact image that will be deployed;
2. pass the smoke tests in dev before prod, and in prod, with rollback on failure;
3. post a notification saying it shipped automatically and which vulnerability it fixed.

It happens at most once a day, and one repository setting switches it off.

For ordinary version updates, Dependabot waits a few days after a release (`cooldown`) so that a bad or malicious one has time to be noticed. Security updates are not delayed by that setting.

## Consequences
- Dependency patches bring in other people's new code with nobody reading it first. The waiting period, the tests and rollback reduce that risk; they don't remove it.
- Dependabot pull requests have to merge themselves once the required checks pass. A merge made with the pipeline's built-in token does not start other workflows, so the deployment has to be started explicitly.
- A fixable operating system vulnerability can be gone from prod within about a day without me.
- Approval moves from each release to the rules. Anyone who can change the workflow on `main` can change what ships unapproved, so workflow changes never qualify and still arrive by pull request.
- It needs a second prod environment in GitHub without required reviewers, limited to `main`, with its own federated credential in Entra.
- A rebuilt image needs its own tag. Today the tag is the commit ID, so a rebuild would overwrite the image that rollback returns to. This refines [0004](0004-build-once-promote.md): still built once and promoted, but a commit can have more than one build.
- The scan must look at the **deployed** image. The daily scan builds a fresh image, which already contains the newest fixes, so it can pass while prod is still vulnerable.
- Ubuntu's packages are installed as soon as they are published, with no waiting period. I accept that because they come from the distribution's signed repositories.
- Rollback can return to an image that has the vulnerability. A working site with a known hole beats a broken one, but the notification must say so.
- Recovery from a genuinely broken build should be tested before this is switched on; so far only a drill has run.
