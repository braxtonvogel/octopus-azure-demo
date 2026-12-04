# Feature map: Notes App (what a user can do)

Shared vocabulary for humans and agents. Each row says what the user sees and where the check lives.
`verify.cjs` walks these rows in a real browser against the real app. When a feature is added or changed, change its row here first.

| # | Feature | What the user sees | Selector | Checked by |
|---|---|---|---|---|
| F1 | Home page | Title "Notes", heading "Notes", a text box, an "Add note" button, no console errors | `h1`, `#note-text`, `button[type=submit]` | `verify.cjs` step 1 |
| F2 | Add a note | Type text, press "Add note", the page reloads and the note is first in the list | `#note-text`, `#notes-list li` | step 2 |
| F3 | Newest first | Notes appear newest at the top | `#notes-list li` | step 2 |
| F4 | Paging | 5 notes per page here (config `Notes:PageSize`); "Older" appears when more exist, "Newer" on page 2+ | `#notes-list ~ nav a` | step 3 |
| F5 | Markup is shown as text | A note like `<b>x</b>` is displayed literally, never run | `#notes-list` | step 4 |
| F6 | Blank note | A note of only spaces is not saved | `#note-text` | step 5 |
| F7 | Length limit | The box accepts at most 500 characters | `#note-text[maxlength=500]` | step 6 |
| F8 | Character counter | "n / 500" under the box, only when the Octopus flag `note-character-counter` is on (off here, so it must be absent) | `#note-counter` | step 7 |

Not covered: the Octopus flag provider (needs Octopus), the real Azure SQL database, Service Bus (see `verification/tla` and `DemoApp.SystemTests`).
