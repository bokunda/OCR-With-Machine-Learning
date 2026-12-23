# GlyphLedger API

Everything the web app does with documents, your own program can do too: upload scans, read the text and fields, search
and export. This page covers signing in with an API key, the endpoints a key can use, and webhooks.

The examples use `https://glyphledger.bitcrafta.com`. For your own server, use its address.

## API keys

Create a key on the **Account** page. It is shown once and only its hash is stored, so copy it right away. Send it with
every request:

```bash
curl https://glyphledger.bitcrafta.com/api/folders -H "X-Api-Key: $GLYPHLEDGER_KEY"
```

A key acts as you: it opens your folders and the folders shared with you. It cannot change the account, make or revoke
keys, set up webhooks, share folders, change a folder's own fields, or confirm document types, because confirming a type
trains the model. A missing, wrong or revoked key gets `401`. The demo account has no keys.

Keep a key on a server. In a web page or a mobile app, anyone could read it.

## Endpoints

| Method and path | What it does |
| --- | --- |
| `GET /api/folders` | Folders you can open |
| `POST /api/folders` | Creates a folder: `{"name": "Invoices"}` |
| `DELETE /api/folders/{id}` | Deletes your folder with everything in it |
| `GET /api/folders/{id}/documents` | Documents in a folder |
| `GET /api/folders/{id}/export?format=xlsx` | Fields of all its documents; also `csv` |
| `POST /api/documents` | Uploads files (below) |
| `GET /api/documents/{id}` | Text, places, fields, tables and codes |
| `GET /api/documents/{id}/pages/{number}/image` | The picture of a page |
| `GET /api/documents/{id}/export?format=json` | Also `txt`, `md`, `pdf` (searchable) and `xlsx` (tables) |
| `PUT /api/documents/{id}/lines` | Corrects text: `{"lines": [{"id": "…", "text": "…"}]}` |
| `PUT /api/documents/{id}/fields` | Corrects fields: `{"fields": {"invoice_number": "12/2026"}}` |
| `POST /api/documents/{id}/reanalyze` | Reads the document again: `{}` |
| `DELETE /api/documents/{id}` | Deletes the document |
| `GET /api/search?q=…` | Lines that contain the text, in Latin or Cyrillic |

### Upload

```bash
curl https://glyphledger.bitcrafta.com/api/documents \
  -H "X-Api-Key: $GLYPHLEDGER_KEY" \
  -F "folderId=$FOLDER_ID" -F "languageHint=auto" -F "files=@invoice.pdf"
```

Files can be PNG, JPG, WEBP, TIFF or PDF, up to 20 MB each. `languageHint` is `auto`, `eng`, `srp_latn`, `srp` or
`multilingual`. The answer is a list with one document for each file, with the status `Pending`: reading happens in the
background. Wait for the webhook, or ask for the document every few seconds until its status is `Ready` or `Failed`.

A file that is already in a folder you can open is refused with `409` and the code `duplicate`. Add
`-F "allowDuplicate=true"` to upload it anyway. An account can upload or read again 60 times in 10 minutes; after that
the answer is `429` with a `Retry-After` header.

### Fields

`extractedFields` depends on the document's type. For an invoice they are `issuer_name`, `issuer_tax_id`, `buyer_name`,
`buyer_tax_id`, `invoice_number`, `issue_date`, `due_date`, `net_amount`, `vat_amount`, `total_amount`, `currency` and
`account`. Amounts are text such as `"1234.50"` and dates such as `"2026-02-03"`, unless a person typed something else;
`correctedFields` names those. A field that was not found is `null`. `customFields` holds the folder's own fields.

### Errors

```json
{ "code": "document_not_found", "message": "Document not found." }
```

Rely on the code. The message is for people and may change.

## Webhooks

Instead of asking whether a document is ready, let GlyphLedger tell you. Add an address on the **Account** page and copy
the secret, which is also shown once. The address must start with `https://`, use port 443 and be on the public internet.

You are told about every document in the folders you can open:

| Event | When |
| --- | --- |
| `document.ready` | The document was read |
| `document.failed` | It could not be read. If it was read before, the old text is still there and the status is `Ready` |
| `test` | You pressed **Send a test** |

```http
POST /your/path HTTP/1.1
Content-Type: application/json
X-GlyphLedger-Event: document.ready
X-GlyphLedger-Delivery: 5b0c2c1e-8f0e-4a57-9a3e-2f6f1f0b7a11
X-GlyphLedger-Signature: t=1767225600,v1=6f2c…

{"event":"document.ready","documentId":"…","type":"Invoice","status":"Ready"}
```

The message holds nothing from the document itself. Ask for that with your API key.

Answer with any `2xx` status within 10 seconds, and do slow work afterwards. Redirects are not followed. A failed
delivery is tried again after 1 minute, 5 minutes, 30 minutes, 2 hours and 12 hours, and then given up. The same message
can arrive twice; `X-GlyphLedger-Delivery` stays the same, so use it to skip repeats.

### Check the signature

`v1` is the HMAC-SHA256, in hex, of the number in `t`, a dot and the raw body, with your secret as the key. Check it
before you trust a message, and refuse old ones.

```python
import hashlib, hmac, time

def is_genuine(secret: str, signature: str, body: bytes) -> bool:
    parts = dict(part.split("=", 1) for part in signature.split(","))
    expected = hmac.new(secret.encode(), f"{parts['t']}.".encode() + body, hashlib.sha256).hexdigest()
    return hmac.compare_digest(expected, parts["v1"]) and abs(time.time() - int(parts["t"])) < 300
```

```js
import { createHmac, timingSafeEqual } from 'node:crypto';

export function isGenuine(secret, signature, body) {
  const { t, v1 } = Object.fromEntries(signature.split(',').map((part) => part.split('=')));
  const expected = createHmac('sha256', secret).update(`${t}.${body}`).digest();
  const received = Buffer.from(v1, 'hex');
  return (
    received.length === expected.length &&
    timingSafeEqual(received, expected) &&
    Math.abs(Date.now() / 1000 - Number(t)) < 300
  );
}
```
