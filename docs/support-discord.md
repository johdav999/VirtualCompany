# Discord customer support

Discord is a channel for the existing Support workflow. `/support` opens a form
in the configured support lobby. A signed submission creates one native case and
one private text channel under the lobby's category. The requester and app have
explicit access. The company can optionally grant a Discord staff role access.
Discord server administrators retain their normal server access. A company can
opt in to automatic intake from new posts in that same support lobby.

Customer messages, edits and deletions enter a durable inbox. Triage, knowledge
retrieval, review, SLA monitoring, owner assignment and resolution use the native
Support services. Drafting runs on behalf of the installation's current company
administrator membership, which is revalidated. Every app-posted reply requires
human approval, current membership and a fresh safety check. A later customer
event blocks an earlier queued approval, including events awaiting processing.

## Hosted app setup

The Virtual Company operator sets up one Discord app for the deployment. All
eligible workspaces install that app through **Connect Discord**. Customer admins
authorize the app for their own servers and select the channels they want to monitor.

1. Create the operator-owned Discord application and bot in the Developer Portal.
   Enable Guild Install, public bot installation and **Requires OAuth2 Code Grant**
   so Discord includes the authorized server in its token response. Enable the
   **Message Content** privileged intent and obtain approval from
   Discord when required. Use a controlled server for the first live check.
2. Register the exact public HTTPS OAuth redirect
   `https://<api-host>/api/support/discord/oauth/callback` and the Interactions
   Endpoint URL `https://<api-host>/api/support/discord/interactions`.
3. Apply pending Discord Support migrations through the normal API deployment.
   Allow outbound HTTPS to `discord.com` and secure WebSockets to Discord's Gateway.
4. Configure the following API-host settings using deployment secret storage.
   Never commit real credentials, expose them to the Web app or put them in logs.

| Setting | Value |
| --- | --- |
| `SupportDiscord__Enabled` | `true` after the app settings are ready |
| `SupportDiscord__ApplicationId` | Discord application ID |
| `SupportDiscord__PublicKey` | Application Ed25519 public key, 64 hex characters |
| `SupportDiscord__ClientSecret` | OAuth client secret |
| `SupportDiscord__BotToken` | Bot token |
| `SupportDiscord__RedirectUri` | Exact registered API callback URL |
| `SupportDiscord__WebBaseUrl` | Trusted public Web origin for the fixed Settings return |

Automatic intake uses the deployment's shared OpenAI gateway. Configure the
provider in the API's secret store and check readiness before offering the
connection to customer workspaces. [Shared AI configuration](shared-agent-ai.md)

Configuration is disabled and empty by default. HTTP loopback URLs are accepted
for local development; public installations require HTTPS. Keep the API host
running for the poller and Gateway listener. SQL Server provides a shared
Gateway-leader lock and company locks across API instances. This implementation
uses one Gateway session; large installations requiring Discord sharding need a
separate capacity change before rollout.

## Company setup and daily use

1. A company owner or administrator opens **Settings → Connections → Discord
   support**. Paste a Discord text channel link to preselect its server and
   channel, or connect and choose from the available channels.
2. Click **Connect Discord** and authorize the app in Discord with a server
   manager account. The install requests `bot applications.commands identify guilds`.
3. Confirm the channel and choose **Start monitoring**. Staff use the Virtual
   Company Support queue by default. Give staff access in Discord when they also
   need the private channels there.

The bot needs Manage Channels, View Channel, Send Messages, Embed Links and Read
Message History where tickets are created. To monitor the selected channel it
needs View Channel and Read Message History there. If a check fails, restore
the indicated access and use **Check again**. An active company Support agent
and the deployment's OpenAI configuration must be available when starting
automatic intake. Demo and synthetic test companies cannot connect live servers.

Customers can use `/support` in the selected lobby. Automatic intake starts
from the time monitoring is enabled or the channel changes. Previously enabled
settings and existing ticket access are retained until an administrator changes
them, and each ticket retains the staff access it received at creation.

The worker checks eligible text posts from non-staff members. It sends the post
text, company name and up to four accessible company knowledge excerpts to
OpenAI. OpenAI judges whether the author is asking for help with the company's
products or services. A clear support classification with reported confidence
of at least 0.85 creates one native case and queues its private channel.
Unclear and unrelated posts are skipped. The original post stays in the lobby,
and replies from Virtual Company go to the private ticket. If classification is
unavailable, the worker backs off and retries from the saved message position.

Staff work in the native Support queue, review the evidence, edit and approve
a draft, then request delivery.
Replies are limited to 2,000 characters, cannot trigger mentions, and include a
small support reply reference for recovery. The destination is always the
case's pinned private conversation; supplied email or thread overrides cannot
redirect the post. Staff with the ticket's Discord role can also reply directly
in Discord. These messages are recorded as outgoing messages without granting
approval to pending drafts.

Resolving or reopening the native case changes its channel name. New customer
activity reopens a resolved case and invalidates unsent drafts. Existing SLA
deadlines are preserved. A successful post means Discord accepted the message;
it does not prove that the customer read it.

Discord identity remains unverified. Display names and user IDs do not match
contacts, customer accounts or financial records automatically. Move account,
billing and payment discussions to verified customer channels. Attachments are
represented by filenames; this connector does not download their content.

## Recovery and operations

* **Ticket creation refused:** restore the app/category permissions, refresh the
  connection, then use **Retry ticket creation** on the case. Known refusals may
  be retried; uncertain creates first search the original channel topic marker.
* **Reply refused:** inspect the native failure, fix access, and prepare a new
  reviewed draft. A known rate-limit refusal can be retried by the existing
  outbox policy. Company ownership and case history are retained.
* **Outcome uncertain:** use **Check the original Discord outcome**. Recovery
  searches the pinned conversation for the app's own matching reply reference
  and exact approved body. It records the original post without posting again.
  Missing, changed or deleted provider evidence leaves the outcome uncertain;
  absence never authorizes another delivery. Escalate that case for provider
  history review instead of creating another delivery.
* **Sync stopped:** check the visible connection failure. Restore installation,
  permissions or Message Content intent, then refresh the connection. AI drafting
  failures retain native failed execution history and do not stop inbound sync.
* **Disconnect:** prevents future ticket provisioning and app posts, preserving
  native cases, messages, audit records and existing Discord channels. Reconnect
  the original server; a server cannot be bound to two companies. A new staff
  role applies to new tickets; old tickets retain and validate their original role.

The Gateway handles live creates, edits and deletes, including bulk deletion,
and resumes only after an event is durably staged. Polling rotates connections
and tickets and catches up new messages with persisted cursors. Edits or deletes
to older messages during a completely offline, non-resumable Gateway session
are not guaranteed to be replayed by Discord. Recovery scans up to 1,000 recent
messages; retained uncertainty must be reviewed if the matching post is older.

## Validation

See the [guided connection acceptance record](verification/support-discord/guided-connection.md)
and the [original Discord acceptance record](verification/support-discord/README.md). Tests use a
controlled provider at the external boundary; they do not claim a live Discord
installation. Before enabling this in a real workspace, validate OAuth,
permissions, `/support`, Message Content events and a reviewed reply in a real
controlled server using deployment-managed credentials.

Provider contracts were checked against Discord's official
[message API](https://github.com/discord/discord-api-docs/blob/main/developers/resources/message.mdx),
[OAuth2](https://github.com/discord/discord-api-docs/blob/main/developers/topics/oauth2.mdx),
[permissions](https://github.com/discord/discord-api-docs/blob/main/developers/topics/permissions.mdx)
and [interaction responses](https://github.com/discord/discord-api-docs/blob/main/developers/interactions/receiving-and-responding.mdx).
