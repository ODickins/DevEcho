---
title: Redirects and streams
group: Processors
---
# Redirects and streams

These three are body writers, so a branch can have only one of them (or one of the other body writers).

## Redirect
Answers with **301, 302, 303, 307 or 308** and a `Location` header. Location is a template, so it can use the request:

```
/orders/{{ request.route.id }}
```

301 and 308 are permanent, 302 and 307 temporary. 303 tells the caller to follow with a GET; 307 and 308 keep the method and body.

## Slow stream
Renders a body like **Scriban body**, then sends it in small pieces with a pause between each, to test client timeouts and progress bars on slow networks.

- **Piece size** is in bytes; pieces never split a character.
- **Pause between pieces** is in milliseconds. 10 pieces with 200 ms take about 2 seconds.
- **Wait before the first piece** sends the status and headers, then waits. Good for testing a client's "time to first byte" timeout.

The Test dialog shows the whole body at once; the pauses only happen on real requests.

## Server-sent events
Streams events as `text/event-stream`, for clients that listen with `EventSource` or similar.

Each row is one event: an **Event name** (optional), **Data** (Scriban), an **Id** (empty uses the event number) and a **Pause before** it goes out. Data with several lines becomes several `data:` lines.

- **Send the list** repeats the rows, e.g. 10 times for 10 progress updates. Templates can use `vars.event_number` (counts from 1 across repeats) and `vars.repeat_number`.
- **Reconnect after** sends `retry:`, the time a browser waits before reconnecting.
- **After the last event** either closes the stream or keeps it open with a keep-alive comment every 15 seconds (for up to 10 minutes), like a real live feed.

Example data for a progress feed:

```
{ "step": {{ vars.event_number }}, "percent": {{ vars.event_number * 10 }} }
```
