# Server Fixes

**Date:** 2026-12-30
**Version:** Unreleased
**Issue:** [#175](https://github.com/MarimerLLC/adjutant/issues/175)

---

## What changed

- **Configuration writes:** every writer of `appsettings.json` now replaces the file in one step, so a
  crash or a full disk leaves the old file instead of half a file. In the server, accounts, provider
  records and sign-in settings share one lock. The CLI reads the file after its last prompt, so it no
  longer drops what the console saved while the prompt was open.
- **Cancellation:** a tool call stops when the client cancels it. Sending an email and writing a draft
  finish once they have started.
- **Bulk tools:** each call has its own limit of 10 parallel operations. Before, all calls shared it.
- **Google sign-in** from the console keeps the port in the redirect address when `ExternalBaseUrl`
  isn't set.
