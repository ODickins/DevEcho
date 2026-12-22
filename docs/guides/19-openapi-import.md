---
title: Import an OpenAPI spec
group: Flows
---
# Import an OpenAPI spec

Have a spec for the API you want to mock? We can make the flows for you: one per endpoint, answering with fake data in the shape the spec describes.

## Import one

1. On **Flows**, press **Import** and pick the **OpenAPI spec** tab.
2. Choose a file, or paste the spec's address and press **Read**. Swagger 2.0 and OpenAPI 3.0, 3.1 and 3.2 all work, as JSON or YAML, up to 25 MB.
3. Tick the endpoints you want. They're grouped **by tag** or **by path**, ticking a folder ticks everything in it, and search narrows the list. Specs with up to 40 endpoints start with everything ticked.
4. Check the **Path prefix** and **Group**, then press **Import**.

The path prefix goes in front of every path. It starts as the path of the spec's first server, so `https://example.com/api/v3` gives `/api/v3`. Clear it if your app's base URL doesn't have it.

**Group** keeps the new flows together on the Flows page, so you can switch them off or export them as one. It starts as the spec's title; pick another, or **No group**. Flows you replace stay in the group they're in.

Endpoints marked **Already a flow** have a flow with the same method and path. If you tick any, we ask whether to keep yours, replace it, or add both.

> We fetch an address from the DevEcho server, not from your browser. In Docker, `localhost` is the container, so use `host.docker.internal` for an API running on your machine, or download the spec and choose the file.

## What you get

Each flow takes any request to its method and path, without checking it, and:

- **Waits 80 ms, give or take 25%**, so it feels like a real service. Change it in the flow's Delay step.
- **Answers with the spec's success status, headers and body.** Enums, formats, lengths, ranges and simple patterns are followed. For the rest we go by the property's name: `email` gets an email address, `createdAt` a date, `unitPrice` a price.
- **Matches the call.** `GET /pets/7` gives pet 7. A JSON body you send comes back in the answer: create a pet called Rex, and the answer is called Rex. Nothing is stored, though, so a later GET won't know about Rex.
- **Has an example request**, so **Test** and **Copy as cURL** work straight away.

The body is an ordinary Scriban template in a Scriban body step. Open the flow and change anything you like.

**Use the spec's examples** answers with the examples written in the spec, where it has them, instead of new fake data every time.

**Check answers against the spec** ends every branch with a [Check response](/guides/checks) step that holds that endpoint's part of the spec. From then on History flags any answer that stops matching, for example after you edit the body or add a step. If a flow is flagged straight away, our fake data doesn't meet something in the spec, such as a pattern the id in your request doesn't follow. Very large schemas are cut off deep inside to keep the flows small, and we accept anything there.

## Ask for an error

When the spec has other answers, such as 404 or 422, each gets its own branch. Ask for one with a `Prefer` header:

```powershell
Invoke-RestMethod http://localhost:5080/api/v3/pet/7 -Headers @{ Prefer = "code=404" }
```

Without the header you always get the success answer. The Catch-all answers for codes the spec doesn't list: with the spec's `default` answer as a 500 if it has one, otherwise with a 404 that says so.

## Things to know

- Very large answers are trimmed: optional parts deep inside are left out.
- For `oneOf` and `anyOf` we use the first choice.
- Files (PDFs, images) are answered with a line of text. Swap in a File download step for a real one.
- References to other files aren't followed. Bundle the spec into one file first.
- Webhooks and callbacks in the spec are skipped.
- `/` and anything under the admin path can't be flows. The result lists what we couldn't import, and why.

## From a script

`POST /admin/api/openapi/import` does the same. Leave out `endpoints` to import them all, and `pathPrefix` to use the spec's own.

```powershell
$body = @{
    text = Get-Content .\openapi.yaml -Raw
    endpoints = @("GET /pet/{petId}", "POST /pet")
    onConflict = "skip" # or replace, keep
    checkAnswers = $true # end each branch with a Check response step
} | ConvertTo-Json
Invoke-RestMethod http://localhost:5080/admin/api/openapi/import -Method Post -Body $body -ContentType "application/json"
```
