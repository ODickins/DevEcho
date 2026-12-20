---
title: XML and SOAP
group: Flows
---
# XML and SOAP

Flows aren't only for JSON. Requests in XML are read for you, templates have helpers to write XML safely, and SOAP services (1.1 and 1.2) can be mocked end to end: picking a branch by operation, answering in the caller's SOAP version, faults, and checking requests against an XSD.

## Reading an XML request

When the body is XML (it starts with `<`, or the Content-Type says XML), templates get it as an object in `request.xml`. Namespaces and prefixes are dropped, so you write names as they look without them:

```xml
<o:Order xmlns:o="urn:orders" id="7">
  <o:Customer>Ada</o:Customer>
  <o:Line sku="A1">Tea</o:Line>
  <o:Line sku="B2">Cake</o:Line>
</o:Order>
```

| You write | You get |
| --- | --- |
| `request.xml.Order.Customer` | `Ada` |
| `request.xml.Order["@id"]` | `7` (attributes start with `@`) |
| `request.xml.Order.Line[1]["@sku"]` | `B2` (repeated elements are a list) |
| `xml.text request.xml.Order.Line[0]` | `Tea` (an element's own text, also when it has attributes) |
| `xml.list request.xml.Order.Line` | always a list, however many `Line`s came |

An element with only text is that text. One with attributes or children is an object: its attributes are `@name`, its own text is `#text`. Since one `Line` is a value and two are a list, use `xml.list` when you loop over something that may come once or many times.

`response.xml`, `previous.xml` and `steps[n].xml` work the same way for XML written by earlier steps.

For anything the object can't say easily, use XPath: `{{ xml.xpath request.body '//Line[@sku="B2"]' }}`. Namespaces are ignored there too, and functions such as `count(//Line)` give their result.

We never load DTDs or external entities, so XML bombs and XXE requests are refused rather than read.

## Writing XML

Set the Scriban body's content type to `application/xml` or `text/xml` (or `application/soap+xml`). The template editor then highlights XML, and the template helper writes values with `xml.escape`, so an `&`, `<` or quote in the data can't break the document:

```xml
<Customer>
  <Name>{{ request.json.name | xml.escape }}</Name>
</Customer>
```

| Helper | What it does |
| --- | --- |
| `xml.escape value` | Escapes `& < > " '` for an element or an attribute |
| `xml.cdata value` | Wraps text in `<![CDATA[ ]]>` |
| `to_xml value "Root"` | Writes an object as XML: `@name` keys become attributes, `#text` the text, lists repeat the element. Add `false` for one line |
| `parse_xml text` | XML text as an object, like `request.xml` |
| `xml.xpath text "expr"` | Runs XPath over XML text |
| `xml.pretty text` | Re-indents XML |

`to_xml` and `parse_xml` sit next to `to_json` and `parse_json`, so turning a JSON request into an XML answer is one line: `{{ to_xml request.json "Customer" }}`.

In the template helper, **Start from example XML** takes the response you want (a whole SOAP envelope is fine), matches each element and attribute to what the request and earlier steps have, and writes the template. Repeated elements matched to a list become a loop. Prefixes and namespaces stay as they are in your example.

When the content type is XML, the helper's checks also say whether the output is well-formed XML.

## SOAP requests

A SOAP envelope also gives templates `request.soap`:

| You write | You get |
| --- | --- |
| `request.soap.operation` | The first element in the Body, e.g. `GetOrder` |
| `request.soap.namespace` | That element's namespace, to answer in |
| `request.soap.body.Id` | The operation's fields (an object like `request.xml`) |
| `request.soap.header` | The SOAP Header as an object |
| `request.soap.version` | `1.1` or `1.2` |
| `request.soap.action` | The SOAPAction header, or `action=` in a SOAP 1.2 content type |

`request.soap` is null when the body isn't a SOAP envelope.

## Picking a branch by operation

Branch conditions have two XML sources:

- **SOAP operation** compares the operation's name, e.g. *SOAP operation equals CancelOrder*. One flow can answer a whole service, a branch per operation.
- **XML body (XPath)** compares what an XPath finds, namespaces ignored: *XML body //Body/GetOrder/Id equals 42*, or *XML body count(//Line) equals 2*. Several matches are joined with commas.

The SOAPAction is a plain header, so a Header condition on `soapaction` works too.

## Answering SOAP

`soap.envelope` wraps your answer in an Envelope and Body, in the same SOAP version as the request:

```xml
{{~ capture inner ~}}
<m:GetOrderResponse xmlns:m="{{ request.soap.namespace }}">
  <m:Id>{{ request.soap.body.Id | xml.escape }}</m:Id>
  <m:Status>Shipped</m:Status>
</m:GetOrderResponse>
{{~ end ~}}
{{ soap.envelope inner }}
```

SOAP 1.1 answers are `text/xml` and 1.2 answers `application/soap+xml`. To follow the request, add a `Content-Type` header of `{{ soap.content_type }}` in Response setup and leave the Scriban body's content type empty.

For a fault, `{{ soap.fault "Order not found" "client" "<code>404</code>" }}` writes the whole envelope: the message, `client` (the caller's fault, the default) or `server`, and optional detail. SOAP expects faults with status 500, so set that in the branch's Response setup. The template helper's **SOAP** button inserts both of these.

The SOAP / XML step (see [Protocols](/guides/protocols)) still helps when you want XPath values saved into `vars`, or a fault answered automatically when the XML is broken or values are missing.

## Checking requests against an XSD

Validate request has an **XML / SOAP (XSD)** mode. The body must be well-formed XML; paste an XSD to check it against too. For a SOAP envelope we check each element inside the Body, so the schema only needs your operations. Set **Failure answer** to **A SOAP fault** to answer in the request's SOAP version, with each problem in the fault's detail, or keep your own failure body: one that starts with `<` is sent as `application/xml`.

## Trying it

In the Test dialog and the flow's example request, the Body tab has **XML**. Pick **SOAP 1.1 envelope** or **SOAP 1.2 envelope** to start from, and we send `text/xml` or `application/soap+xml` to match. SOAP 1.1 services usually want a `SOAPAction` header too, which you add on the Headers tab. **Fill with fake data** works for XML bodies, filling elements such as `Email` or `Name`.

## Templates

**New from template** has a SOAP services category: the EU VIES VAT check, the classic calculator.asmx service, and an "any operation" service that echoes whatever operation you call. They're a good place to see all of the above working together.
