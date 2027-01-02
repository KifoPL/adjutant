# Limits on Recurring Events in ICS Feeds

**Date:** 2026-12-31
**Version:** 3.3.0
**Security advisory:** [GHSA-hr4r-2vc2-8p42](https://github.com/MarimerLLC/adjutant/security/advisories/GHSA-hr4r-2vc2-8p42), found, reported and fixed by [KifoPL](https://github.com/KifoPL)

---

## What changed

- **ICS feeds now have the limit that CalDAV accounts already had**: at most 10,000 occurrences for one
  recurring event in the queried date range. Before, one event in a subscribed feed could use up the
  memory of the server.
- **One query, for ICS and CalDAV, lists at most 50,000 occurrences over all events.** Many events, each
  just below the limit for one event, could do the same as a single large one. The work for events
  outside the queried range is limited as well, for example for a series that starts centuries ago.
- **An ICS feed can have at most 10 MB.**
- **The limit for one event, for ICS and CalDAV, now also counts:**
  - a rule with `COUNT` from the start of its series, because Ical.Net expands it from there
  - exception rules (`EXRULE`)
  - every match of a weekday in a monthly or yearly rule

Over a limit, the tool error asks for a narrower date range. A rule with a very large `COUNT` that
started long ago can be over the limit for every date range.
