# IMAP Drafts Folder Lookup

**Date:** 2026-12-29
**Issue:** [#172](https://github.com/MarimerLLC/adjutant/issues/172)

---

## What changed

- The draft tools now find an IMAP account's Drafts folder by name when the server doesn't mark one as
  SPECIAL-USE `\Drafts`: the only top-level folder named `Drafts`, in any letter case. Before, they
  failed until someone set `draftsFolder` on the account.
- The `drafts` alias of `get_emails`, `search_emails` and `move_email` now uses the same folder as the
  draft tools. Before, it ignored `draftsFolder`.

`draftsFolder` still comes first, then the server's own mark. With no such folder, or two that differ only
in letter case, the tools still fail with an error that names the setting.

## Known limits

- Translated folder names are not recognized. Set `draftsFolder` for those.
