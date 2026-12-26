# Contributing to Lim Desktop

Thank you for your interest in contributing to **Lim Desktop**!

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

The code license does not cover Fizibox trademarks — all of them carry the **Fizibox** prefix (Fizibox, Fizibox Lim, Fizibox Luna, Fizibox.OS) — nor their logos. Contributions must not add new uses of those marks outside the official product, and forks must follow [TRADEMARKS.md](./TRADEMARKS.md).

## Clean-Room & Public-Ready Rules

1. **Original code only**: All contributions must be clean-room implementations authored for Lim Desktop. Do not copy code from third-party proprietary or decompiled binaries.
2. **No secrets or internal addresses**: Never commit API keys, signing certificates, internal hostnames, or private NuGet feed credentials.
3. **Public dependencies only**: The solution must build cleanly using public packages from `nuget.org` (including public `Luna.Sdk` packages when applicable).
4. **Design System compliance**: UI changes must follow **Fizibox Design System v3.1/v3.2** (`.NET 10`, `WPF + WPF-UI`, bundled `Oswald` + `Be Vietnam Pro`, token-driven styling, compact density: 14px main text, 20px line height, 6px table cell padding, 20px page titles).
5. **Bilingual UI**: All user-facing strings must be localized (Vietnamese primary, English parallel).

## Development Workflow

```bash
dotnet restore
dotnet build
dotnet test
```

Open a Pull Request with a clear summary, linked issue, and test verification notes.
