---
title: Add fake data to a real API's reply
group: Usage examples
---
# Add fake data to a real API's reply

**What you want:** call a real API, keep its JSON as it is, and put a list of fake records at one place in it. It helps when the real API works but its test account has no orders, or too few to test paging with.

Say the real API answers `GET /customers/42` with an empty list:

```
{ "id": 42, "name": "Acme Ltd", "data": { "currency": "GBP", "orders": [] } }
```

Your app should get the same reply with orders in it:

```
{ "id": 42, "name": "Acme Ltd", "data": { "currency": "GBP", "orders": [
  { "id": "60b66ffe-e2a1-2509-1b28-e92fb2ce32c3", "customer": "Harold Kreiger", "total": 90.03 },
  { "id": "6c8e4392-f2d8-e84e-f15b-b97423331785", "customer": "Allie Koss", "total": 22.70 }
] } }
```

Three steps do it: **Webhook** fetches the reply, **Fake data** makes the list, and **Scriban body** puts the two together.

## Build the flow

1. On **Flows**, press **New flow**. Give it a name, pick **GET** and enter the path your app calls, here `/customers/{id}`.
2. In the Catch-all branch, press **Add processor** and choose **Webhook**:
   - **Method**: `GET`
   - **URL**: the real address, for example `https://api.example.com/customers/{{ request.route.id }}`
   - **Headers**: whatever the API needs. To pass on your app's own key, add `Authorization` with the value `{{ request.headers["authorization"] }}`.
   - **Body**: clear it, as a GET doesn't need one.
   - **Save result as**: `upstream`
   - **If it fails**: **Stop and return 502**
3. Add **Fake data**:
   - **Save result as**: `fake`
   - **Make**: **A list of records**, then choose how many
   - **Values**: one row per field. Here, `id` (Random › UUID), `customer` (Person › Full name) and `total` (Finance › Amount).
4. Add **Scriban body** with this template:

```
{{
  payload = vars.upstream.json
  payload.data.orders = vars.fake
}}
{{ to_json payload }}
```

5. Press **Test**, set the path to `/customers/42` and press **Send**. Then press **Create flow**.

`payload.data.orders` is the place in the JSON, so change it to suit your API. If `orders` isn't there yet, we add it, but `data` has to exist.

## Put it somewhere else

Swap the `payload.data.orders = vars.fake` line for one of these:

| To | Write |
| --- | --- |
| Add to the end of the real list | `payload.data.orders = array.add_range payload.data.orders vars.fake` |
| Add to the start of the real list | `payload.data.orders = array.add_range vars.fake payload.data.orders` |
| Insert one record at a position (the first is 0) | `payload.data.orders = array.insert_at payload.data.orders 1 vars.fake[0]` |
| Change one field of one record | `payload.data.orders[0].customer = vars.fake[0].customer` |
| Add to a reply that is itself a list | `payload = array.add_range payload vars.fake` |

To insert the whole list part way through, here after the first record:

```
{{
  payload = vars.upstream.json
  orders = payload.data.orders
  start = array.limit orders 1
  rest = array.offset orders 1
  payload.data.orders = array.add_range (array.add_range start vars.fake) rest
}}
{{ to_json payload }}
```

To fake one field in every real record, for example to hide real names, leave out the Fake data step and loop:

```
{{
  payload = vars.upstream.json
  for order in payload.data.orders
    order.customer = fake.name
  end
}}
{{ to_json payload }}
```

## Good to know

- **Same data every time.** Set **Same data for** on Fake data to `{{ request.route.id }}`, and customer 42 always gets the same orders.
- **An error from the real API.** **If it fails** covers no connection and no reply in time. A 404 or 500 still counts as a reply, so the flow carries on. If the reply has no `data`, the caller gets a 500 saying ``Object `payload.data` is null``. Open the request on **History** to see the status the API sent.
- **Very long numbers.** Whole numbers over 9,007,199,254,740,991 can change in their last digits. Ids sent as text are safe.
- **The template helper's preview.** **Fake outside calls** is on there by default, so there is no real reply to add to and the preview shows an error. Switch it off to preview with the real reply. Leave it off in Debug too.
- **An API on your own machine.** In Docker, `localhost` is the container, so use `host.docker.internal` in the URL.

See also [Calling other systems](/guides/calls), [Fake data](/guides/data) and [Templates](/guides/scriban).
