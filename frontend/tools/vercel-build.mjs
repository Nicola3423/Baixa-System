import { spawnSync } from 'node:child_process';

const vercelEnvironment = (process.env.VERCEL_ENV ?? 'preview').toLowerCase();
const requestedConfiguration = process.env.ANGULAR_CONFIGURATION?.toLowerCase();
const allowedConfigurations = new Set(['production', 'staging']);

if (requestedConfiguration && !allowedConfigurations.has(requestedConfiguration)) {
  console.error('[vercel-build] ANGULAR_CONFIGURATION deve ser "production" ou "staging".');
  process.exit(2);
}

const configuration = requestedConfiguration
  ?? (vercelEnvironment === 'production' ? 'production' : 'staging');
const npmArguments = ['run', 'build', '--', '--configuration', configuration];
const npmEntrypoint = process.env.npm_execpath;
const command = npmEntrypoint ? process.execPath : 'npm';
const commandArguments = npmEntrypoint ? [npmEntrypoint, ...npmArguments] : npmArguments;

console.log(
  `[vercel-build] VERCEL_ENV=${vercelEnvironment}; ANGULAR_CONFIGURATION=${requestedConfiguration ?? 'auto'}; Angular configuration=${configuration}`,
);

const result = spawnSync(
  command,
  commandArguments,
  { stdio: 'inherit', env: process.env },
);

if (result.error) {
  console.error(`[vercel-build] Falha ao iniciar o build: ${result.error.message}`);
  process.exit(1);
}

process.exit(result.status ?? 1);
