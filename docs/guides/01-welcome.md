---
title: Welcome to DevEcho
group: Getting started
---
# Welcome to DevEcho

We give developers an easy way to mock the upstream APIs their app depends on, so you can build and test against them with no costs: no paid API calls, no sandbox accounts, no rate limits. And when your app sends email, point it at our SMTP inbox to see exactly how each message will look, without delivering any mail.

- **Any path works.** A request to a path no flow handles gets a 404 that echoes the request back, so you can see what your app sent.
- **Flows** decide the answers. A flow matches a method and a path, then picks one of its branches by looking at the request.
- **History** keeps every request and response for a while, so you can look at what happened and replay it.
- **The Inbox** catches every email sent to our SMTP port (2525 by default), and shows the messages your flows post, such as a fake SMS or a queue message. Nothing is passed on.
- **Everything we serve for ourselves lives under the admin path** (`/admin` by default): this UI, its assets and the management API at `/admin/api`. Flows can never use a path that starts with it.

## The pages

| Page | What it is for |
| --- | --- |
| Dashboard | How many requests came in, how fast we answered and how many failed. |
| Flows | Build and change the mock responses. |
| History | Every request we answered, with its full request, response and trace. |
| Stores | What your flows remember between requests, to look through and change. |
| Inbox | Every email we caught, with its HTML, text, headers, raw source and attachments, and every message your flows posted. |
| Traffic | Every call your apps made through our debugging proxy. |
| Identity | Pretend sign-in providers, such as Entra ID and Okta, with the people and apps you set up. |
| Guides | This manual. |

## Right-click for more

**Right-click** a processor, branch, flow, group or any row in History, Stores, Inbox, Traffic and Identity to see what you can do with it, such as switch it off, copy its id or delete it. On a touch screen, hold your finger on it. With a keyboard, focus it and press the menu key or **Shift + F10**.

Text boxes, code editors, selected text and links to other places keep your browser's own menu. To get it anywhere else, hold **Shift** while you right-click.

Next, [run DevEcho](/guides/running), [build your first flow](/guides/first-flow) and [catch your app's email](/guides/inbox). For step-by-step answers to "how do I…?", see **Usage examples** in this manual.
