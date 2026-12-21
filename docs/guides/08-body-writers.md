---
title: Body writers
group: Processors
---
# Body writers

## Scriban body
Renders a template as the body, with a content type. See [Templates](/guides/scriban).

## Static body

Sends the body exactly as you type it. We don't run Scriban on it, so `{{ }}`, `{%` and anything else goes out untouched, and we don't check it as a template when you save. Pick the Content-Type and the editor colours the body to match. Use it for fixed JSON, XML or HTML that happens to contain braces, or when you just want a plain answer with no templating.

## File download
Upload a file (up to 50 MB) and we send it back with Content-Type, Content-Length and Content-Disposition. Choose **Attachment** to download or **Inline** to show it in the browser.

## Static file
Serves a file from the fixtures folder (`/data/fixtures` in Docker). The **File** setting is a template, by default `{{ request.route.rest }}`, so a flow on `/assets/{**rest}` serves the whole folder. Paths can't leave the folder.

### Uploading fixture files

The Static file card lists the files in the fixtures folder. **Upload** puts a file there from your computer, optionally into a subfolder (say `users`), so you don't need to copy it into the container yourself. If a file with that name is already there, we ask before replacing it. **Use** fills the path in for you, and **Delete** removes a file once you confirm, so the folder doesn't fill up forever. File and folder names can't climb out of the fixtures folder (no `..`, drive letters or odd characters).

The same actions are in the API: `GET {admin}/api/fixtures`, `POST {admin}/api/fixtures` (multipart: `file`, `folder`, `overwrite`; 409 when the file exists) and `DELETE {admin}/api/fixtures?path=users/1.json`.

## Sequence
A list of responses (status, content type, body). Each call gets the next one: in order and start again, in order then keep the last, or at random. **Separate sequence per** gives each API key (or anything else) its own position.

## Proxy to real upstream
Forwards the request to a real service and sends its reply back. With **Record replies** on, each new reply is saved as a draft branch, so you can turn real traffic into mocks.

## Record and replay

Calls the real API the first time a request comes in, saves its reply in a store, and serves the saved reply every time after, so you can work offline and keep tests stable. **A recording matches on** decides what counts as the same request: method and path, plus the query, plus the body. **Always call the API and record again** refreshes the recordings; **Only replay** never calls out and answers 404 with an `errorMessage` when nothing is recorded. Recordings live in the store you name (the card lists them), scoped to the flow, so you can look at or delete them. The call uses the same network rules as Proxy and Webhook, so it can't reach blocked addresses or our own ports.

## Async job

Mocks a long-running job in two flows. The **start** step answers `202 Accepted` with a `Location` header pointing at the status URL (write `{{ job.id }}` in it) and an optional `Retry-After`. The **status** step reads the job id from the URL (for example `{{ request.route.id }}`) and answers pending a few times, or until some seconds have passed, then answers with the result you wrote in the start step. Unknown job ids get 404. Templates can read `job.id`, `job.url`, `job.polls`, `job.progress` (0 to 100) and `job.created_at`. Jobs are kept in memory for an hour.

## Multipart response

Builds a `multipart/mixed`, `form-data`, `related` or `alternative` body from parts. Each part has a name, a Content-Type, an optional file name and a body written as a Scriban template. Leave **Boundary** empty and we make one.
