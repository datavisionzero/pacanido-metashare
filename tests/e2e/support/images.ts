import { createHash, createHmac } from "node:crypto";
import { crc32, deflateSync } from "node:zlib";

// Test images generated in code, the size reader for the optimized WebP files the server returns, and the bucket
// setup of the suite's S3-compatible storage container. No binary fixture is committed.

function chunk(type: string, data: Buffer): Buffer {
  const length = Buffer.alloc(4);
  length.writeUInt32BE(data.length);
  const body = Buffer.concat([Buffer.from(type, "ascii"), data]);
  const crc = Buffer.alloc(4);
  crc.writeUInt32BE(crc32(body) >>> 0);
  return Buffer.concat([length, body, crc]);
}

/**
 * A PNG of the given size with a gradient seeded by `seed`, so images of different seeds are different files. Large
 * sizes compress well, so a 3840 × 2160 cover stays small in memory and on the wire.
 */
export function png(width: number, height: number, seed = 0): Buffer {
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header[8] = 8; // bit depth
  header[9] = 2; // RGB
  const row = 1 + width * 3;
  const raw = Buffer.alloc(row * height);
  const r = (seed * 53) % 256;
  const g = (seed * 97 + 80) % 256;
  for (let y = 0; y < height; y++) {
    const offset = y * row;
    raw[offset] = 0;
    const b = Math.floor((y / height) * 255);
    for (let x = 0; x < width; x++) {
      const pixel = offset + 1 + x * 3;
      raw[pixel] = (r + Math.floor((x / width) * 128)) % 256;
      raw[pixel + 1] = g;
      raw[pixel + 2] = b;
    }
  }
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk("IHDR", header),
    chunk("IDAT", deflateSync(raw, { level: 9 })),
    chunk("IEND", Buffer.alloc(0)),
  ]);
}

/** The width and height of a WebP file, from its first chunk (VP8, VP8L, or VP8X). */
export function webpSize(data: Buffer): { width: number; height: number } {
  if (data.toString("ascii", 0, 4) !== "RIFF" || data.toString("ascii", 8, 12) !== "WEBP") {
    throw new Error("Not a WebP file.");
  }
  const kind = data.toString("ascii", 12, 16);
  if (kind === "VP8X") {
    return {
      width: 1 + data.readUIntLE(24, 3),
      height: 1 + data.readUIntLE(27, 3),
    };
  }
  if (kind === "VP8 ") {
    return {
      width: data.readUInt16LE(26) & 0x3fff,
      height: data.readUInt16LE(28) & 0x3fff,
    };
  }
  if (kind === "VP8L") {
    const bits = data.readUInt32LE(21);
    return { width: (bits & 0x3fff) + 1, height: ((bits >> 14) & 0x3fff) + 1 };
  }
  throw new Error(`Unknown WebP chunk ${kind}.`);
}

export interface StorageAccess {
  endpoint: string;
  region: string;
  accessKey: string;
  secretKey: string;
}

function sha256(value: string | Buffer): string {
  return createHash("sha256").update(value).digest("hex");
}

function hmac(key: string | Buffer, value: string): Buffer {
  return createHmac("sha256", key).update(value).digest();
}

/** Sends one request to the storage container signed with AWS Signature Version 4. */
export async function signedStorageRequest(
  access: StorageAccess,
  method: "PUT" | "GET" | "DELETE",
  path: string,
): Promise<Response> {
  const url = new URL(path, access.endpoint);
  const amzDate = new Date().toISOString().replace(/[:-]|\.\d{3}/g, "");
  const date = amzDate.slice(0, 8);
  const payload = sha256("");
  const signedHeaders = "host;x-amz-content-sha256;x-amz-date";
  const canonical = [
    method,
    url.pathname,
    url.searchParams.toString(),
    `host:${url.host}\nx-amz-content-sha256:${payload}\nx-amz-date:${amzDate}\n`,
    signedHeaders,
    payload,
  ].join("\n");
  const scope = `${date}/${access.region}/s3/aws4_request`;
  const toSign = ["AWS4-HMAC-SHA256", amzDate, scope, sha256(canonical)].join("\n");
  let key = hmac(`AWS4${access.secretKey}`, date);
  key = hmac(key, access.region);
  key = hmac(key, "s3");
  key = hmac(key, "aws4_request");
  const signature = createHmac("sha256", key).update(toSign).digest("hex");
  return fetch(url, {
    method,
    headers: {
      "x-amz-date": amzDate,
      "x-amz-content-sha256": payload,
      Authorization: `AWS4-HMAC-SHA256 Credential=${access.accessKey}/${scope}, SignedHeaders=${signedHeaders}, Signature=${signature}`,
    },
  });
}

/** Creates a private bucket. The container answers 503 for a moment after it starts, so this retries. */
export async function createBucket(access: StorageAccess, bucket: string): Promise<void> {
  for (let attempt = 1; ; attempt++) {
    const response = await signedStorageRequest(access, "PUT", `/${bucket}`);
    if (response.ok) return;
    if (response.status !== 503 || attempt === 60) {
      throw new Error(`Creating the test bucket failed with ${response.status}.`);
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
}

/** The keys of the objects in a bucket, from a signed ListObjectsV2 request. */
export async function listObjects(access: StorageAccess, bucket: string): Promise<string[]> {
  const response = await signedStorageRequest(access, "GET", `/${bucket}?list-type=2`);
  if (!response.ok) throw new Error(`Listing the bucket failed with ${response.status}.`);
  const xml = await response.text();
  return [...xml.matchAll(/<Key>([^<]+)<\/Key>/g)].map((match) => match[1]!);
}
