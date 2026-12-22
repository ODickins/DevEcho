---
title: Catching email and messages in the Inbox
group: Getting started
---
# Catching email and messages in the Inbox

The Inbox has two tabs. **Email** holds the mail your app sends to our SMTP server. **Messages** holds what your flows post: a fake SMS, a push notification, a queue message or any other event. Each tab shows its unread count, and **Inbox** in the top bar shows both together. Most of this page is about email; **Messages from your flows** is further down.

We run an SMTP server next to the mock API. Point your app's mail settings at it and every message lands on the **Inbox** page instead of in someone's real mailbox, so you can check how it looks without delivering anything.

## Point your app at us

| Setting | Value |
| --- | --- |
| Host | `localhost` from your machine, or `devecho` from another container in the same Compose project |
| Port | `2525` |
| Security | None, or STARTTLS if your client asks for it. We never require it. |
| Username and password | Not needed. If your app insists on signing in, any username and password work. |

If apps reach us some other way, such as a Kubernetes LoadBalancer that exposes port 25 for our 2525, see **Running behind a load balancer** below.

We accept any sender and any recipient. Nothing is relayed onwards. **Connection settings** at the top of the Inbox shows these values, and **Send a sample** drops a sample message in so you can try the page before your app is wired up.

## STARTTLS

We offer STARTTLS on the same port, so clients that want an encrypted connection can upgrade and clients that don't stay plain. Messages that came in over STARTTLS show a **STARTTLS** badge.

Unless you give us a certificate, we run our own small certificate authority. The first time we start, we create the **DevEcho Development CA** (valid for 10 years) and use it to issue the SMTP certificate. Both are kept next to the database (`devecho-ca.pfx` and `smtp-certificate.pfx`, in the `/data` volume in Docker), so they stay the same across restarts. The SMTP certificate covers `localhost`, `devecho`, `127.0.0.1` and your `PublicHost`. When you change `PublicHost`, or the certificate is close to expiring, we issue a new one from the same CA, so you never have to trust anything again.

### Trust our CA

Trust the CA once on each developer machine, and every certificate we issue from it is accepted with no extra code. Under **Connection settings**, press **Download CA certificate** to save `devecho-ca.crt`. You can also fetch it from `/admin/api/mail/ca.crt`.

**Windows** (PowerShell as Administrator):

```powershell
Import-Certificate -FilePath "$HOME\Downloads\devecho-ca.crt" -CertStoreLocation Cert:\LocalMachine\Root
```

Use `Cert:\CurrentUser\Root` instead to trust it for your account only, without admin rights. .NET apps on Windows pick it up straight away.

**macOS:**

```bash
sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain ~/Downloads/devecho-ca.crt
```

**Linux** (Debian, Ubuntu, and most containers based on them):

```bash
sudo cp devecho-ca.crt /usr/local/share/ca-certificates/devecho-ca.crt
sudo update-ca-certificates
```

On Fedora and RHEL, copy it to `/etc/pki/ca-trust/source/anchors/` and run `sudo update-ca-trust`.

To remove it later, delete the certificate called "DevEcho Development CA" from the same store. If you delete `devecho-ca.pfx` from the data folder, we create a new CA, and you have to trust that one instead.

To use your own certificate, mount it into the container and point us at it:

```yaml
environment:
  DevEcho__Smtp__CertificatePath: /certs/mail.pfx
  DevEcho__Smtp__CertificatePassword: your-password
volumes:
  - ./certs:/certs:ro
```

A PEM certificate works too: set `DevEcho__Smtp__CertificatePath` to the certificate and `DevEcho__Smtp__CertificateKeyPath` to its key. With your own certificate, we don't create a CA and there's nothing to download.

## Running behind a load balancer

Inside the container we always listen on `DevEcho__Smtp__Port` (2525). When apps reach us at another address, tell us what it is, so **Connection settings** shows the right values and our certificate covers that name:

```yaml
env:
  - name: DevEcho__Smtp__PublicHost   # the LoadBalancer IP or DNS name apps use
    value: "10.20.30.40"
  - name: DevEcho__Smtp__PublicPort   # the port the LoadBalancer exposes
    value: "25"
```

The Kubernetes Service maps the public port onto ours:

```yaml
apiVersion: v1
kind: Service
metadata:
  name: devecho-smtp
spec:
  type: LoadBalancer
  selector:
    app: devecho
  ports:
    - name: smtp
      port: 25
      targetPort: 2525
```

Keep `/data` on a persistent volume, so the CA you trusted survives pod restarts.

## Reading mail

The list on the left shows the newest mail first, and the message you pick opens on the right. On a phone or tablet you see one at a time. The list updates live while **Live** is on. Unread mail is bold.

Open a message to see:

- **HTML**: the HTML body, shown in a locked-down frame (no scripts, forms or links that navigate). Inline images (`cid:`) are shown. Images from the internet are blocked until you click **Load remote images**, so opening a message doesn't tell its sender you read it.
- **Text**: the plain text part.
- **Headers**: every header, in order.
- **Raw**: the message exactly as we received it. The download icon saves it as an .eml file, to open in a mail client.
- **Attachments**: each one downloads with its own name. Inline images are listed too.

Recipients that were sent the message but appear in neither To nor Cc are shown as **Bcc**.

## Searching

Pick where to search, then type:

- **Everything**: recipient, sender, subject and content together.
- **Recipient**: To, Cc and Bcc.
- **Sender**: From and the envelope sender.
- **Subject**.
- **Content**: the text and HTML bodies.

Search ignores case. The up and down arrows on a message move to newer and older mail within the search.

## Sending from a flow

A **Send email** step can deliver straight to the Inbox: set **Deliver to** to **Our Inbox (built in)**. New steps start that way. The message appears in the Inbox with "from a Send email step" beside its time. Choose **An SMTP server** to send through a real server instead.

## Messages from your flows

When you mock an API that sends something other than email, post what it was asked to send to the **Messages** tab and watch it arrive. Two steps do it, both in the **Calls** group:

- **Post to inbox** posts anything. Give it a **Channel**, such as `SMS` or `Push`, and a **Body**; **Title**, **From**, **To** and **Details** are optional. All of them can use templates.
- **Publish message** with **Deliver to** set to **Our Inbox (built in)** stands in for a broker. The queue, topic or routing key becomes the channel, and what the broker would have been told (exchange, key, message ID, headers) shows under **Details**. No broker is needed.

For a fake SMS API that takes `{ "from": "...", "to": "...", "text": "..." }`, add a Post to inbox step like this, then answer the way the real API would:

| Setting | Value |
| --- | --- |
| Channel | `SMS` |
| From | `{{ request.json.from }}` |
| To | `{{ request.json.to }}` |
| Body | `{{ request.json.text }}` |

Pick a channel at the top of the list to see only its messages, or type to search the channel, title, sender, recipient, flow name and content. **View the request** on a message opens the History entry that caused it, and the button beside it opens the flow. Messages posted by a **Test** or **Debug** run have no History entry, so they don't have that button. **Post a sample** drops one in so you can try the page.

Your tests can read messages too: `GET /admin/api/messages?channel=SMS&search=...` lists them, and `GET /admin/api/messages/{id}` has the full body and details.

## Keeping it tidy

The bin icon on a message deletes it; the bin in the toolbar empties the tab you're on. Mail and messages older than the retention period (7 days by default) are cleaned up automatically.

## Settings

| Environment variable | Default | What it does |
| --- | --- | --- |
| `DevEcho__Smtp__Enabled` | `true` | Turns the SMTP listener on or off. Send email steps can still deliver to the Inbox when it's off. |
| `DevEcho__Smtp__Port` | `2525` | Port we listen on inside the container. Map it in Docker (`2525:2525`). |
| `DevEcho__Smtp__Retention` | `7.00:00:00` | How long mail and messages are kept. `0` keeps them forever. |
| `DevEcho__Smtp__MaxMessageSize` | `26214400` | Largest message we accept, in bytes (25 MB). Bigger ones are refused. |
| `DevEcho__Smtp__MaxStoredMessages` | `10000` | Most messages we keep. Past it, the oldest are deleted as new mail arrives. `0` means no limit. Messages from flows have a limit of their own, the same size. |
| `DevEcho__Smtp__MaxStoredBytes` | `1073741824` | Most bytes of mail we keep (1 GB). Past it, the oldest are deleted. `0` means no limit. Messages from flows have a limit of their own, the same size. |
| `DevEcho__Smtp__PublicHost` | | Host name or IP apps use to reach us, when it isn't localhost. Shown in Connection settings and added to our certificate. |
| `DevEcho__Smtp__PublicPort` | `Port` | Port apps connect to, when it differs from the one we listen on. |
| `DevEcho__Smtp__StartTls` | `true` | Offers STARTTLS. Clients may still send in plain text. |
| `DevEcho__Smtp__CertificatePath` | (issued by our CA) | Your own certificate (`.pfx`, `.p12` or PEM). |
| `DevEcho__Smtp__CertificateKeyPath` | | The key for a PEM certificate. |
| `DevEcho__Smtp__CertificatePassword` | | Password for the `.pfx` or an encrypted PEM key. |
