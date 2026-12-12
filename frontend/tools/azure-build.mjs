import { copyFileSync, existsSync, readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { spawnSync } from 'node:child_process';

const requestedConfiguration = (process.env.ANGULAR_CONFIGURATION ?? 'production').toLowerCase();
const allowedConfigurations = new Set(['production', 'staging']);

if (!allowedConfigurations.has(requestedConfiguration)) {
  console.error('[azure-build] ANGULAR_CONFIGURATION deve ser "production" ou "staging".');
  process.exit(2);
}

const gatewayUrlOverride = process.env.API_GATEWAY_URL?.trim();
const envFilePath = resolve(
  process.cwd(),
  `src/environments/environment.${requestedConfiguration}.ts`,
);
const originalEnvContent = readFileSync(envFilePath, 'utf8');

try {
  if (gatewayUrlOverride) {
    let parsedUrl;
    try {
      parsedUrl = new URL(gatewayUrlOverride);
    } catch {
      console.error('[azure-build] API_GATEWAY_URL deve ser uma URL HTTPS válida.');
      process.exit(2);
    }
    if (parsedUrl.protocol !== 'https:') {
      console.error('[azure-build] API_GATEWAY_URL em staging/production deve usar HTTPS.');
      process.exit(2);
    }

    const normalizedGateway = parsedUrl.origin;
    const updatedEnv = originalEnvContent.replace(
      /apiGatewayUrl:\s*'[^']*'/,
      `apiGatewayUrl: '${normalizedGateway}'`,
    );
    writeFileSync(envFilePath, updatedEnv, 'utf8');
  }

  const npmArguments = ['run', 'build', '--', '--configuration', requestedConfiguration];
  const npmEntrypoint = process.env.npm_execpath;
  const command = npmEntrypoint ? process.execPath : 'npm';
  const commandArguments = npmEntrypoint ? [npmEntrypoint, ...npmArguments] : npmArguments;

  console.log(
    `[azure-build] ANGULAR_CONFIGURATION=${requestedConfiguration}; API_GATEWAY_URL=${gatewayUrlOverride ?? '(default)'}`,
  );

  const result = spawnSync(command, commandArguments, { stdio: 'inherit', env: process.env });
  if (result.error) {
    console.error(`[azure-build] Falha ao iniciar o build: ${result.error.message}`);
    process.exit(1);
  }
  if ((result.status ?? 1) !== 0) {
    process.exit(result.status ?? 1);
  }

  const swaConfigSrc = resolve(process.cwd(), 'staticwebapp.config.json');
  const swaConfigDest = resolve(process.cwd(), 'dist/frontend/browser/staticwebapp.config.json');
  if (existsSync(swaConfigSrc)) {
    copyFileSync(swaConfigSrc, swaConfigDest);
    if (gatewayUrlOverride) {
      const origin = new URL(gatewayUrlOverride).origin;
      const swaConfig = JSON.parse(readFileSync(swaConfigDest, 'utf8'));
      swaConfig.globalHeaders['Content-Security-Policy'] =
        `default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; form-action 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:; connect-src 'self' ${origin}`;
      writeFileSync(swaConfigDest, `${JSON.stringify(swaConfig, null, 2)}\n`, 'utf8');
    }
  }
} finally {
  writeFileSync(envFilePath, originalEnvContent, 'utf8');
}
