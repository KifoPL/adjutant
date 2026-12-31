# The Account Form No Longer Loads Stored Passwords

**Date:** 2026-12-31
**Version:** 3.3.0
**Security advisory:** [GHSA-3jpg-w4vm-3cx9](https://github.com/MarimerLLC/adjutant/security/advisories/GHSA-3jpg-w4vm-3cx9), found, reported and fixed by [KifoPL](https://github.com/KifoPL)

---

## What changed

- **The edit page of an IMAP, CalDAV/CardDAV or Exchange account no longer sends the stored password to
  the browser.** The field is empty and shows that a password is stored. An empty field keeps it, as the
  Google client secret already did.
- **Another server needs the password again.** When the host of an account changes, by a field, a DAV
  preset or another provider record, the form asks for the password instead of sending the stored one to
  the new server. A changed port or path on the same host does not need it.
- After a save, the form is empty again, so a new password does not stay in the browser.
