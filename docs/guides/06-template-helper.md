---
title: Template helper
group: Flows
---
# Template helper

Writing a template with loops and ifs by hand is fiddly. The template helper is a bigger editor that knows what the template can read and shows what it makes as you type.

Every setting that takes a template or expression has it. Multi-line templates have a **Template helper** button above them. One-line settings, such as a URL, a header, a key, a branch condition or a cell in a table, have a small icon at the end of the box.

## What it shows

When it opens, we run the steps before this one against a sample request, the same way Test does. Then:

- **What we have here** lists everything the template can read at that point: `request`, `vars` (with the step that set each one), `store`, `response`, `previous` and `steps`, with the sample's values in grey. Click a row to insert it. Outside `{{ }}` it goes in as `{{ to_json … }}`; inside it goes in as the bare path. Inside a loop, a list's "each item" values are written with the loop's name, e.g. `item.name`.
- **Preview** renders your template against that state as you type.
- **Checks** say whether the template parses, renders and gives valid JSON. They also list any value that was empty in the sample (underlined in the editor) and, if you started from an example, anything that differs from it.

## The sample request

By default the sample is the latest request this flow received. Pick **Blank request**, or **Edit sample** to change the path, query, headers or body.

The helper never changes anything outside the preview. **Fake outside calls** is on by default, so webhooks, email and proxies pretend instead of calling out. Store changes are never saved. Delays are skipped, and Sequence and Rate limit counters are read without moving on. Nothing goes into History.

## Building blocks

- **Loop over a list** writes a `for` loop that outputs a JSON array, with commas between the items. Pick the fields to write for each item.
- **If / else** builds a condition, offering the tests that fit the value: a list gets "has items" and "has more than … items" (counted with `array.size`), a number gets comparisons, text gets equals, contains and starts with, true/false gets is true or is false, and an object gets has a value or has the field. Press Tab to move from the "then" text to the "else" text.
- **JSON value** and **Default if missing** insert a value with `to_json`, so text is quoted and escaped for you. `??` supplies the default.
- **Fake value** lists every fake value by category, with a search box. Click one to insert it. It changes on every request.
- **Function** lists every function templates can call: ours, such as `remove_whitespace` and `to_json`, and all of Scriban's for text, lists, dates, numbers and more. Point at one to see what it does and an example. With the cursor after a value inside `{{ }}`, it goes in as `| function`.

Inside a JSON string, such as `"email": "…"`, values go in without `to_json`, so you don't get two pairs of quotes.

## One-line settings and expressions

A one-line setting stays on one line, so Enter does nothing there. An expression (Set variables, Paginate) is written without `{{ }}`, and the preview shows its value as JSON.

Some settings can read names that only exist while their step runs, such as `job` in an Async job's bodies or `message` in a WebSocket reply. The helper fills those with sample values.

## The example request

The flow's example request uses the same helper for its path, query, headers and body. It has no request or earlier steps to read, only fake data and functions. Its own editor shows **What it sends** beside the form: the whole request with its templates filled in.

## Bodies that aren't JSON

The Scriban body's **Content type** picks the editor's highlighting: JSON, XML, HTML, YAML, JavaScript, CSS, Markdown and GraphQL are highlighted, anything else (`text/plain`, `text/csv`...) shows as plain text. When it isn't JSON, the helper writes values as they are instead of with `to_json`, a loop writes one line per item, the preview skips the JSON check, and **Start from example JSON** is hidden.

The expand buttons beside the template and the preview open them in a large dialog.

## Start from example JSON

Paste the response you want back, or a JSON Schema for it. We list each field and guess where its value comes from by name and type, so `orderId` finds `request.json.order_id`. A list is filled from a list, and its fields then offer that list's items. Change any guess with its dropdown, or keep the example's value. **Replace the template with this** writes the whole template, loops included.
