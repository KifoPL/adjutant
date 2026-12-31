# IMAP and SMTP Always Use TLS

**Date:** 2026-12-31
**Version:** 3.3.0
**Security advisory:** [GHSA-wmjh-vfx3-fv9q](https://github.com/MarimerLLC/adjutant/security/advisories/GHSA-wmjh-vfx3-fv9q), found, reported and fixed by [KifoPL](https://github.com/KifoPL)

---

## What changed

- **IMAP and SMTP connections are always encrypted.** Ports 993 and 465 use TLS from the start. Every
  other port, including the default SMTP port 587, requires STARTTLS. Before, a server that did not
  offer STARTTLS got the password in clear text, and so did someone on the network path who removed
  the offer.
- When a server doesn't offer STARTTLS, the tool error says so, and the password is not sent.

## Upgrade notes

- An account on a server without any TLS stops working. Use the server's TLS port, or turn on
  STARTTLS on the server.
