# Guided Discord support acceptance

The local Blazor settings and case pages used the real API, authorization,
queue and outbox with disposable SQLite. The fixtures controlled the Discord
and OpenAI boundaries. The SQL Express test used a separate disposable database.

| Flow | Role | Verified result |
| --- | --- | --- |
| Connect from a pasted channel link | Company owner | Discord authorization preselects the specified server. The callback prefills the channel and waits for confirmation. |
| Recover a missing channel permission | Company owner | The alert names the channel and permission. **Check again** activates monitoring when access is restored. |
| Start monitoring with workspace staff access | Company owner | A new Discord post creates one case and one private channel. The requester and app have explicit access. |
| Review and deliver a reply | Support staff | A reviewed reply is posted once. A lost acknowledgement is reconciled without a duplicate post. |
| Open connection settings | Restricted member | Connection settings are inaccessible. |
| Open the connected settings and case on mobile | Company owner, Swedish UI | The channel and delivery status are readable at 390 px with no horizontal scrolling. |

| Issue | Severity | Acceptance check | Result |
| --- | --- | --- | --- |
| GDS-01 Setup required operator configuration from the workspace admin | P1 | The admin pastes the link, authorizes the app and confirms the prefilled channel. | Verified with controlled Discord authorization. |
| GDS-02 A Discord staff role was required for private tickets | P1 | Start monitoring with no staff role, create a case from a new post and deliver a reviewed reply. | Verified. Existing tickets retained their pinned staff roles in the API regression. |
| GDS-03 Permission recovery offered two retry paths | P2 | Show one **Check again** action and the exact missing permission. | Verified in the final browser replay. |

The focused API suite passed 36 checks, including the SQL upgrade and protection
against rolling back while role-free tickets exist. The focused Web suite passed
18 checks and the Web-to-API Discord contract passed. EF reported no pending
model changes. The final browser replay recorded seven scenarios and zero page
errors. The three isolated test hosts were stopped. Local captures are in
`.local/discord-guided-uat/browser-final`.

Live provider verification is pending. It requires the deployed API, the
operator-managed Discord app and OpenAI configuration, and a controlled Discord
server authorized by its manager. [Hosted app setup](../../support-discord.md)
