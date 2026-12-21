---
title: Timing
group: Processors
---
# Timing

These make a mock behave like a real API in time: slow, uneven, sleepy, busy, or only up at certain hours. They never wait in the template helper's preview.

## Delay

Waits before answering, to make the mock behave like a slow API. **Random margin** adds or removes up to that percentage each time: 500 ms with 20% waits between 400 and 600 ms.

Put it after a body writer to delay the whole response, or between two calls to space them out.

## Latency profile

Waits a realistic random time instead of a flat one. You give the fastest, the median (p50), p95, p99 and the slowest time; half the calls come in under p50, 95 in 100 under p95, and so on, with a long tail like real traffic. Each value must be at least the one before it.

## Cold start

The first call after a quiet spell is slow, then calls are fast, like a serverless function or a sleeping container waking up. After **Goes cold after** minutes with no calls, the next call waits the cold time again. Later steps read `vars.cold_start.cold` (true or false) and `vars.cold_start.waited_ms`. Each step keeps its own clock, and restarting DevEcho makes everything cold again.

## Load latency

Gets slower as more requests to the flow run at the same time: the wait is the one-request time plus the extra for each other request in flight, up to the longest wait. Set **Answer 503 from this many at once** to answer `503` with an `errorMessage` and `Retry-After: 1` when overloaded. Later steps read `vars.load.concurrent`.

## Time window

Acts differently at certain times. Pick the days (`Mon,Wed` or `Mon-Fri`), a from and until time, and an IANA time zone such as `Europe/London`. A window whose until is earlier than its from runs past midnight and belongs to the day it starts on, so Fri 22:00 until 06:00 covers early Saturday. Inside the window we either answer with the status, body and `Retry-After` you set (a maintenance window), or carry on and save `vars.<name>.inside`, `.local_time` and `.day` for later branches and templates.

## Freeze clock

Pins `date.now` for the steps after it, so templates that print dates give the same answer every time, and you can test edge cases like 29 February or the end of a year. **Stopped at a moment** takes an ISO date and time (you can template it, say from a request header). **Shifted from now** moves the clock by days.hours:minutes:seconds, for example `-7.00:00:00` for a week ago; after a fixed moment it shifts from that moment. Time window uses the frozen time too.

## Hang

There's no separate Hang step: Fault injection already hangs and drops connections, and its **Then close after (seconds)** setting decides how long a hang lasts. Weighted random can hang a share of calls.
