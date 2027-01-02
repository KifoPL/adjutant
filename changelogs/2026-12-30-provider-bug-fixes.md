# Email and Contact Provider Fixes

**Date:** 2026-12-30
**Issue:** [#174](https://github.com/MarimerLLC/adjutant/issues/174)

---

## What changed

- **`update_contact` on Google accounts** keeps the parts of the name and organization that weren't given.
  Before, changing the given name removed the surname, and changing the job title removed the company. A
  `displayName` on its own now replaces the full name.
- **`update_draft` and the reply and forward drafts on Microsoft accounts** check the attachments before
  they write anything. Before, a file over the 3 MB limit left the draft without its old attachments, or an
  unfinished draft behind.
- **`search_emails`** includes the last day when `toDate` has no time. Before, only Exchange accounts did.
  On Gmail and IMAP, which compare whole days, a `toDate` with a time also covers its whole day.
- **`search_emails` with dates on Microsoft accounts** reads further pages until it has enough emails in the
  range. Before, newer matches could hide all of them.
- **`delete_email` and sent copies on IMAP accounts** use the folder that the server marks as `\Trash` or
  `\Sent` when the configured (or default Gmail) folder doesn't exist. So do the `trash` and `sentitems`
  aliases.
- **`search_contacts` on Microsoft accounts** also finds contacts by company and by full email address, and
  accepts an apostrophe, as in `O'Brien`.

## Known limits

- Microsoft Graph returns at most 1,000 results for a search, so emails beyond them are not found.
- Microsoft Graph matches a contact's email address only as a whole, not by its beginning.
