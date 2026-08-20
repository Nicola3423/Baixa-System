import { createHmac, randomUUID } from 'node:crypto';

if (process.env.NODE_ENV === 'production') {
  console.error('The development token generator is disabled in production.');
  process.exit(2);
}

const secret = process.env.JWT_SECRET;
if (!secret || Buffer.byteLength(secret, 'utf8') < 32) {
  console.error('JWT_SECRET must contain at least 32 UTF-8 bytes.');
  process.exit(2);
}

const now = Math.floor(Date.now() / 1000);
const header = { alg: 'HS256', typ: 'JWT' };
const payload = {
  sub: process.argv[2] || 'local-development-user',
  iss: process.env.JWT_ISSUER || 'korpo-auth',
  aud: process.env.JWT_AUDIENCE || 'korpo-services',
  iat: now,
  nbf: now - 5,
  exp: now + 2 * 60 * 60,
  jti: randomUUID(),
};

const encode = (value) => Buffer.from(JSON.stringify(value)).toString('base64url');
const unsignedToken = `${encode(header)}.${encode(payload)}`;
const signature = createHmac('sha256', secret)
  .update(unsignedToken)
  .digest('base64url');

process.stdout.write(`${unsignedToken}.${signature}`);
