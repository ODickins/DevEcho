---
title: Protocols
group: Processors
---
# Protocols

These speak a protocol rather than plain HTTP. GraphQL, WebSocket, gRPC and OAuth / OIDC server write the answer themselves, so each counts as the branch's body writer. SOAP / XML reads the request and goes with a body writer.

## GraphQL

Point the flow at `POST /graphql` and add rows: an operation name (or `*` for any), an optional Scriban condition, and either data (Scriban JSON) or an error message. The first row that fits answers `{ "data": ... }` or `{ "errors": [ ... ], "data": null }`. Batched requests (a JSON array) get an array back. Templates read `vars.graphql.operation_name`, `.operation_type` (query or mutation), `.query` and `.variables`, so `{{ vars.graphql.variables.id }}` gives the id the caller asked for. When no row fits we answer a GraphQL error, or `data: null`.

## SOAP / XML

Reads values from a SOAP or plain XML request with XPath into `vars.<name>.values`, plus `.operation` (the first element in the Body), `.namespace`, `.action` (SOAPAction), `.version` (1.1 or 1.2), `.body` (the operation as an object), `.header` and `.body_xml`. Switch on **Ignore namespaces** to write `//GetUser/id` instead of prefixed paths. Broken XML, or a missing value when you ask for all of them, answers a SOAP fault in the right version's shape (or carries on and saves `.error`). **Always answer with a fault** mocks an upstream that's failing. We never load DTDs or external entities. Templates can also read the request straight from `request.soap` and `request.xml` without this step; see [XML and SOAP](/guides/xml-and-soap).

## WebSocket

Accepts a WebSocket on the flow's path (use GET). It can send a greeting on connect, answer messages by rules (equals, contains, regex, has a JSON field, anything), echo or ignore what no rule fits, push a message on a timer, and close when quiet or after some minutes. A plain HTTP request to the flow gets `426 Upgrade Required`. History keeps the conversation as a transcript with status 101.

## gRPC

Upload your `.proto` on the step, then set the flow to `POST /package.Service/Method` and pick the method. Write the reply as JSON (Scriban allowed); templates read `vars.grpc.request` (the decoded request), `vars.grpc.method` and `vars.grpc.metadata`. Pick a gRPC status other than OK to answer an error with a message. Unary calls only.

gRPC-Web (`application/grpc-web`, `application/grpc-web+proto`) works on the normal port, over HTTP/1.1, so browser clients and tools like grpcurl's web mode can call it. Native gRPC needs HTTP/2 without TLS (h2c), which Kestrel doesn't accept on a port that also speaks HTTP/1.1. To call it with a native gRPC client, give DevEcho an extra HTTP/2-only endpoint, for example `Kestrel__Endpoints__Grpc__Url=http://+:5081` and `Kestrel__Endpoints__Grpc__Protocols=Http2`, and publish that port.

## OAuth / OIDC server

A pretend sign-in server for local development. Set the flow to `ANY /oauth/{**endpoint}` and the base path to `/oauth`. It serves:

| Path | What it does |
| --- | --- |
| `/.well-known/openid-configuration` | Discovery document |
| `/jwks`, `/public-key.pem` | The RS256 signing key |
| `/authorize` | Signs in straight away as the user you set and redirects with a code (PKCE supported) |
| `/token` | authorization_code, refresh_token, client_credentials and password grants |
| `/userinfo`, `/introspect`, `/revoke`, `/logout` | The usual extras |

Add clients with their redirect URIs, the scopes, the audience, token lifetime and extra claims (Scriban). The signing key is made once and kept, encrypted, beside the database, so tokens stay valid across restarts. Never use it for anything real.

# Response tweaks

## Set cookie

Sets or deletes cookies on the response: value (Scriban), max age (leave empty for a session cookie), path, domain, SameSite, HttpOnly and Secure. SameSite None needs Secure.

## Compress

Compresses the body with Brotli, gzip or deflate and sets `Content-Encoding`. **Best the caller accepts** reads `Accept-Encoding`. Put it after the body writer; it doesn't work with streams (Slow stream, Server-sent events) and skips bodies smaller than the size you set.
