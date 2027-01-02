# Contributing to Lim Desktop

Thank you for your interest in contributing to **Lim Desktop**!

By participating you agree to follow our [Code of Conduct](https://github.com/Fizibox-Corp/.github/blob/main/CODE_OF_CONDUCT.md).

## Developer Certificate of Origin (DCO)

All commits must include a `Signed-off-by:` line certifying that you have the right to submit the code under the **Mozilla Public License 2.0 (MPL-2.0)**:

```bash
git commit -s -m "feat: add BYOM provider configuration dialog"
```

## License Header

New source files should start with the MPL-2.0 notice (or the SPDX short form):

```csharp
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
```

```csharp
// SPDX-License-Identifier: MPL-2.0
```

Do not change the license header of third-party files.

## Trademarks

The code license does not cover Fizibox trademarks — all of them carry the **Fizibox** prefix (Fizibox, Fizibox Lim, Fizibox Luna, Fizibox.OS) — nor their logos. Contributions must not add new uses of those marks outside the official product, and forks must follow [TRADEMARKS.md](https://github.com/Fizibox-Corp/.github/blob/main/TRADEMARKS.md).

## Clean-Room & Public-Ready Rules

1. **Original code only**: All contributions must be clean-room implementations authored for Lim Desktop. Do not copy code from third-party proprietary or decompiled binaries.
2. **No secrets or internal addresses**: Never commit API keys, signing certificates, internal hostnames, or private NuGet feed credentials.
3. **Public dependencies only**: The solution must build cleanly using public packages from `nuget.org` (including public `Luna.Sdk` packages when applicable).
4. **Design System compliance**: UI changes must follow **Fizibox Design System v3.1/v3.2** (`.NET 10`, `WPF + WPF-UI`, bundled `Oswald` + `Be Vietnam Pro`, token-driven styling, compact density: 14px main text, 20px line height, 6px table cell padding, 20px page titles).
5. **Bilingual UI**: All user-facing strings must be localized (Vietnamese primary, English parallel).

## Development Workflow

This GitHub repository is the canonical home of the public Lim Desktop source. Pull requests are welcome.

1. **Discuss first** for anything larger than a small fix: open an issue (bug report or feature request) so we can agree on the approach before you invest time.
2. **Fork** the repository and create a topic branch from `main` (for example `fix/tts-barge-in` or `feat/byom-dialog`).
3. **Build and test** locally (Windows, .NET 10 SDK):

   ```bash
   dotnet restore Lim.Desktop.slnx
   dotnet build Lim.Desktop.slnx -c Release
   dotnet test Lim.Desktop.slnx -c Release
   ```

4. **Sign off** every commit (`git commit -s`). Forgot? Run `git rebase --signoff origin/main` and force-push your branch.
5. **Open a Pull Request** against `main` and fill in the template: a clear summary, the linked issue, how you verified it, and screenshots for UI changes. Keep each PR focused on one change.

### What happens next

- **Checks**: the `CI` (build & test on Windows) and `DCO` checks must pass. Workflows from first-time contributors start after a maintainer approves them.
- **Review**: a maintainer listed in [CODEOWNERS](./.github/CODEOWNERS) reviews the PR. Please resolve every review conversation; pushing new commits dismisses earlier approvals.
- **Merge**: maintainers merge with squash (one commit per PR) once checks and review are green. Your authorship and `Signed-off-by` are kept.
- **Releases**: official builds, signed update catalogs and GitHub Releases are produced only by Fizibox. A merged change ships in the next official release.

Security issues must not be reported in public issues or PRs; follow [SECURITY.md](https://github.com/Fizibox-Corp/.github/blob/main/SECURITY.md).
