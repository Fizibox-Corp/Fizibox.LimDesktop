# Security Policy

## Reporting a Vulnerability

If you discover a security vulnerability in **Fizibox Lim Desktop**, please do **not** open a public issue.
Report it privately through GitHub (**Security** tab -> **Report a vulnerability**) or by emailing **security@fizibox.com**, with:

- Affected version and Windows build
- Steps to reproduce or minimal proof of concept
- Potential impact (privilege escalation, sandbox bypass, credential exposure, etc.)

We aim to acknowledge reports within 48 hours and coordinate a fix before public disclosure.

## Security Principles in Fizibox Lim Desktop

1. **Least Privilege by Default**: The main desktop app runs under the current Windows user context. Elevated privileges are never required for chat, BYOM, quick translate, or meeting overlays.
2. **Permission & Sandbox First**: Local AI tools are gated by a 4-tier permission engine (`Auto`, `Ask`, `Passkey`, `Denied`) and a path sandbox that blocks system directories, root drives, user home roots, and credential stores (`.ssh`, `.aws`, `.gnupg`, Windows `Credentials`/`Protect`/`Crypto`).
3. **High-Risk Tools Disabled by Default**: Sensitive tools (local network scanning, Defender/Firewall control, shell/Python execution, local voiceprint enrollment) are **OFF by default**, require explicit **Windows Hello / Passkey** verification plus a clear warning to enable, display a persistent visual indicator while active, write local audit logs, and can be locked out by IT administrators via Windows Registry / GPO. See [USER_GUIDE.md](./USER_GUIDE.md).
4. **Local Secret Protection**: Refresh tokens (Luna mode) and API keys (BYOM mode) are encrypted at rest with Windows DPAPI (`CurrentUser`). No secrets, certificates, or internal endpoints are stored in this repository.
5. **Safe Updates**: Delta/full update directories reject junctions/symlinks (`ReparsePoint`), enforce non-inherited ACLs, and verify SHA-256 digests before applying.
