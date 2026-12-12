# Korpo — Sistema de Notas Fiscais

Monorepo de um sistema distribuído **100% orientado a eventos (Event-Driven)** de estoque e faturamento, pronto para implantação completa na **Microsoft Azure** (configuração 100% pelo **Portal da Azure**, sem código IaC no repositório). A stack efetiva é Angular 20.3 no frontend e ASP.NET Core 8 nos dois microsserviços, com API Gateway nginx, bancos PostgreSQL 16 independentes, Redis como dependência opcional, EF Core Migrations, **comunicação entre microsserviços exclusivamente via RabbitMQ** (CQRS + Transactional Outbox/Inbox + Saga assíncrona + retry TTL + DLQ), observabilidade ponta a ponta (logs JSON, OpenTelemetry W3C, Prometheus, Grafana/Jaeger local e Azure Monitor/Application Insights) e CD via **GitHub Actions OIDC**.

> Estado da nuvem: os workflows de CD Azure OIDC (`cd-staging.yml` e `cd-prod.yml`) e o build de frontend (`frontend/tools/azure-build.mjs` + `frontend/staticwebapp.config.json`) estão versionados e prontos, mas nenhum ambiente Azure foi criado a partir deste workspace. Siga o [passo a passo pelo Portal da Azure](#passo-a-passo-pelo-portal-da-azure-sem-iac) abaixo para cadastrar todos os recursos diretamente em `portal.azure.com`.

## Arquitetura

### Comunicação 100% via RabbitMQ (zero HTTP entre microsserviços)

Não existe chamada HTTP direta entre `faturamento-service` e `estoque-service` (nem endpoints `/api/internal/estoque/*`, nem `EstoqueHttpClient`, nem tokens S2S entre os serviços). Os dois microsserviços conversam **somente através do RabbitMQ**:

1. **Replicação de catálogo (CQRS Read Model):** toda criação, atualização ou remoção lógica em `estoque-service` grava um evento (`estoque.produto.criado`, `estoque.produto.atualizado`, `estoque.produto.removido`) no Transactional Outbox. O `faturamento-service` consome a fila `faturamento.produtos.catalogo` (com Inbox idempotente e guarda de versão) e mantém a projeção local `produtos_catalogo` no `faturamento_db`. Ao criar ou editar uma nota fiscal, o faturamento resolve os produtos **localmente no PostgreSQL**, mantendo disponibilidade mesmo se o estoque estiver fora do ar.
2. **Impressão e baixa de estoque (Saga assíncrona):** `POST /api/notas/{id}/imprimir` (e alias `/imprimir-async`) reserva a chave de idempotência, grava o comando `faturamento.baixa.solicitada` em `outbox_messages` na mesma transação e retorna imediatamente **`202 Accepted`** com `Location: /api/notas/{id}/impressao`. O `estoque-service` consome a fila `estoque.baixa.solicitada`, aplica a baixa atômica com deduplicação dupla (`inbox_messages` + `idempotency_keys`) e emite `estoque.baixa.confirmada` ou `estoque.baixa.rejeitada`. O `faturamento-service` consome `faturamento.baixa.resultado`, fecha a nota (`FECHADA`) ou registra o motivo da rejeição, enquanto o frontend Angular realiza polling automático em `GET /api/notas/{id}/impressao`.

### Ambiente local (Docker Compose)

```text
                         http://localhost:4200
┌─────────┐              ┌──────────────────────────┐
│ Browser │─────────────►│ Angular 20.3             │
└────┬────┘              │ polling em /impressao    │
     │                   └──────────────────────────┘
     │ API: http://localhost:8080
     ▼
┌──────────────────────────────────────────────────────────────────────┐
│ nginx API Gateway :8080                                              │
│ JWT │ CORS │ 100 req/min/IP │ correlation ID │ headers de segurança │
└──────────────┬──────────────────────────────────┬────────────────────┘
               │ /api/produtos                   │ /api/notas
               ▼                                  ▼
      ┌───────────────────┐                      ┌──────────────────────┐
      │ estoque-service   │  (SEM HTTP S2S)      │ faturamento-service  │
      │ ASP.NET Core 8    │                      │ ASP.NET Core 8       │
      │ :8081             │                      │ :8082                │
      └────┬─────────┬────┘                      └────┬────────────┬────┘
           │         │  100% AMQP (Outbox/Inbox/DLQ)  │            │
           │         │  • estoque.produto.* ──────────┼──► CQRS    │
           │         │  • faturamento.baixa.solicitada◄─── Saga    │
           │         │  • estoque.baixa.confirmada/   │            │
           │         │    rejeitada ──────────────────┼──► Saga    │
           │         └─────────►┌──────────────────┐◄─┘            │
           │                    │ RabbitMQ 4       │               │
           │                    │ :5672 / UI:15672 │               │
           │                    │ metrics :15692   │               │
           │                    └──────────────────┘               │
           ▼                                                       ▼
      ┌───────────────────┐                               ┌──────────────────────┐
      │ PostgreSQL 16     │                               │ PostgreSQL 16        │
      │ estoque_db :5433  │                               │ faturamento_db :5434 │
      │ + outbox/inbox    │                               │ + produtos_catalogo  │
      └─────────┬─────────┘                               │ + outbox/inbox       │
                │                                         └──────────┬───────────┘
                └───────────────────────┬────────────────────────────┘
                                        ▼
                                  ┌───────────┐
                                  │ Redis 7   │
                                  │ :6379     │
                                  └───────────┘

Perfil opcional (--profile observability):
  estoque-service + faturamento-service + rabbitmq ──► Prometheus :9090 ──► Grafana :3000
  estoque-service + faturamento-service (OTLP/W3C) ──► Jaeger     :16686 (:4317/:4318)
```

O `docker-compose.override.yml` é carregado automaticamente e seleciona o target de desenvolvimento do frontend. Para uma execução local semelhante à produção, sem o override e com nginx servindo a SPA, use `docker compose -f docker-compose.yml up --build`.

### Arquitetura completa na Microsoft Azure

```text
┌─────────┐     HTTPS CDN Global     ┌──────────────────────────────────────┐
│ Browser │─────────────────────────►│ Azure Static Web Apps (Angular 20.3) │
└────┬────┘                          │ staticwebapp.config.json (CSP/HSTS)  │
     │                               └──────────────────────────────────────┘
     │ HTTPS TLS 1.2+ (único ponto de entrada público de API)
     ▼
┌──────────────────────────────────────────────────────────────────────────────────┐
│ Azure Virtual Network (10.0.0.0/16) — brazilsouth                                │
│                                                                                  │
│  ┌────────────────────────────────────────────────────────────────────────────┐  │
│  │ Subnet snet-aca (10.0.0.0/23) — Azure Container Apps Environment          │  │
│  │                                                                            │  │
│  │  ┌──────────────────────────────────────────────────────────────────────┐  │  │
│  │  │ ca-korpo-gateway-<env> (Ingress HTTPS externo, nginx + X-Gateway-Token)│  │
│  │  └──────────────────┬───────────────────────────────────┬───────────────┘  │  │
│  │                     │ HTTP interno (:80)                │ HTTP interno     │  │
│  │                     ▼                                   ▼                  │  │
│  │  ┌─────────────────────────────────┐  ┌─────────────────────────────────┐  │  │
│  │  │ ca-korpo-estoque-<env>          │  │ ca-korpo-faturamento-<env>      │  │  │
│  │  │ Ingress interno • KEDA RabbitMQ │  │ Ingress interno • KEDA RabbitMQ │  │  │
│  │  │ + job-korpo-estoque-migrations  │  │ + job-korpo-faturamento-migr.   │  │  │
│  │  └───────────────┬─────────────────┘  └────────────────┬────────────────┘  │  │
│  │                  │      Somente AMQP interno (:5672)   │                   │  │
│  │                  └────────►┌───────────────────┐◄──────┘                   │  │
│  │                            │ ca-korpo-rabbitmq │ (TCP interno, sem IP púb.)│  │
│  │                            │ RabbitMQ 4        ├──► Azure Files (/var/lib) │  │
│  │                            └───────────────────┘   (ou AMQPS via Key Vault)│  │
│  └──────────────────────────────┬──────────────────────────┬──────────────────┘  │
│                                 │                          │                     │
│  ┌──────────────────────────────▼──────────────────────────▼──────────────────┐  │
│  │ Subnet snet-postgres (10.0.2.0/24) + Private DNS privatelink.postgres...   │  │
│  │ Azure Database for PostgreSQL – Flexible Server 16 (SSL Require, privado)  │  │
│  │   • estoque_db (produtos, idempotency_keys, outbox, inbox)                 │  │
│  │   • faturamento_db (notas, itens, produtos_catalogo, idempotency, outbox)  │  │
│  └────────────────────────────────────────────────────────────────────────────┘  │
└──────────────────────────────────────────────────────────────────────────────────┘
           │                            │                             │
           ▼                            ▼                             ▼
┌─────────────────────┐  ┌──────────────────────────┐  ┌──────────────────────────┐
│ Azure Cache for     │  │ Azure Key Vault (RBAC)   │  │ Azure Monitor            │
│ Redis (TLS :6380)   │  │ + User-Assigned Managed  │  │ • Log Analytics (JSON)   │
│ soft dependency     │  │   Identity (AcrPull +    │  │ • Application Insights   │
└─────────────────────┘  │   Key Vault Secrets User)│  │ • Managed Prometheus     │
                         │ + Azure Container Reg.   │  │ • Managed Grafana (prod) │
                         └──────────────────────────┘  └──────────────────────────┘

GitHub Actions (OIDC Federated Identity — zero senhas de Service Principal ou de banco no GitHub):
  • ci.yml:         lint .NET/Angular + testes PG/Redis/RabbitMQ + coverage 80% + Docker/Trivy
  • cd-staging.yml: ACR build → Migration Jobs → atualização Container Apps → Static Web Apps → smoke test
  • cd-prod.yml:    SHA de main com CI verde + DEPLOY → ACR build → Migration Jobs → Container Apps → SWA → smoke
```

Os serviços são stateless quanto a sessão e estado de negócio. Idempotência, projeção CQRS (`produtos_catalogo`) e tabelas de Outbox/Inbox ficam no PostgreSQL. Apenas o `api-gateway` possui ingress HTTPS público no Container Apps Environment; `estoque-service`, `faturamento-service`, `rabbitmq` e o PostgreSQL Flexible Server operam exclusivamente em rede interna da VNet. Nas rotas de negócio, o gateway injeta `X-Gateway-Token` lido do Azure Key Vault via Managed Identity e as APIs validam simultaneamente esse segredo e o JWT Bearer.

## Stack efetiva

| Camada | Tecnologia |
|---|---|
| Frontend | Angular 20.3 standalone, Angular Material/CDK 20.2, RxJS 7.8, Reactive Forms, polling assíncrono em `/impressao` |
| Gateway | nginx, `auth_request`, `X-Gateway-Token`, CORS explícito, rate limiting por `X-Forwarded-For` e DNS dinâmico (`168.63.129.16` na Azure) |
| APIs | .NET 8, ASP.NET Core Controllers, JWT Bearer, Problem Details RFC 7807, Clean Code (`Extensions/`, `Persistence/Entities`, `Persistence/Configurations`, `Repositories/Impressao`, `Messaging/*`) |
| Persistência | PostgreSQL 16 (Azure Database for PostgreSQL Flexible Server), EF Core 8 e Npgsql 8.0.9 (`MinPoolSize=0`, `MaxPoolSize=5` por processo) |
| Migrações | EF Core Migrations 8 executado em Container Apps Jobs (`job-korpo-*-migrations-<env>`) antes do rollout |
| Mensageria | **100% RabbitMQ 4** (`RabbitMQ.Client` 7.1.2 nativo), CQRS (`produtos_catalogo`), Saga assíncrona (`202 Accepted`), Transactional Outbox/Inbox, Publisher Confirms, ACK manual, Retry TTL (`1s`/`5s`/`30s`), DLQ e autoscaling KEDA |
| Redis | Azure Cache for Redis (TLS `:6380`, `StackExchange.Redis` 2.8.24); soft dependency operacional |
| Observabilidade | logs JSON estruturados, `X-Correlation-ID`, OpenTelemetry W3C (`traceparent`/`tracestate`), Prometheus/Grafana/Jaeger locais e Log Analytics + Application Insights (OTLP Agent) + Managed Prometheus/Grafana na Azure |
| Cloud / Deploy | Microsoft Azure **100% configurada pelo Portal da Azure (sem IaC)**: Azure Container Apps, ACR, Key Vault, Managed Identity, Azure Static Web Apps e GitHub Actions OIDC |

O frontend utiliza Angular `20.3.36`, CLI/build `20.3.43`, Material/CDK `20.2.14`, Angular ESLint `20.7.0`, ESLint `9.39.5` e TypeScript `5.9.3`, com zero vulnerabilidades em `npm audit --omit=dev`.

Validação local atual:
- **Frontend:** ESLint aprovado (0 warnings), `72/72` testes, cobertura de `97,94%` em linhas (`429/438`), `89,50%` em branches (`179/200`) e `100%` em funções (`170/170`).
- **Backend:** `dotnet format --verify-no-changes` aprovado, builds Release com `-warnaserror` (0 warnings, 0 erros), snapshots EF Core sem mudanças pendentes (`20` migrations em estoque e `31` migrations em faturamento, incluindo `produtos_catalogo`), e `127` testes unitários e de contrato aprovados localmente (`62` estoque e `65` faturamento), além de `24` testes de integração (`16` estoque e `8` faturamento contra PostgreSQL 16, Redis 7 e RabbitMQ 4) prontos para execução com serviços nativos no CI (ignorados localmente porque o daemon Docker local estava desligado).
- **Workflows & Compose:** `actionlint` (0 erros) e `docker compose config --quiet` aprovados. Esses são resultados locais; workflows remotos e provisionamento Azure dependem da execução na sua conta GitHub/Azure.

## Execução local

### Pré-requisitos

- Docker Desktop ou Docker Engine com Compose v2;
- portas `3000`, `4200`, `4317`, `4318`, `5433`, `5434`, `5672`, `6379`, `8080`, `8081`, `8082`, `9090`, `15672` e `16686` livres (`3000`/`4317`/`4318`/`9090`/`16686` apenas no perfil `observability`);
- apenas para desenvolvimento fora de containers: .NET SDK 8 e Node.js 20.19+.

### Variáveis de ambiente

Copie [`.env.example`](.env.example) para `.env` se desejar sobrescrever os defaults locais. Nunca reutilize segredos de exemplo em staging ou produção.

| Grupo | Variáveis principais |
|---|---|
| PostgreSQL | `POSTGRES_USER`, `POSTGRES_PASSWORD`, `ESTOQUE_DATABASE_URL`, `FATURAMENTO_DATABASE_URL`, `ESTOQUE_MIGRATION_DATABASE_URL`, `FATURAMENTO_MIGRATION_DATABASE_URL` |
| Segurança | `JWT_SECRET`, `JWT_ISSUER`, `JWT_AUDIENCE`, `GATEWAY_SERVICE_TOKEN`, `CORS_ALLOWED_ORIGIN` |
| Mensageria | `RABBITMQ_URL`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `RABBITMQ_VHOST`, `RABBITMQ_ENABLED`, `RABBITMQ_PREFETCH_COUNT`, `RABBITMQ_CONSUMER_TIMEOUT_SECONDS`, `RABBITMQ_MAX_RETRIES` |
| Cache e Observabilidade | `REDIS_URL`, `GRAFANA_ADMIN_USER`, `GRAFANA_ADMIN_PASSWORD`, `OTEL_EXPORTER_OTLP_ENDPOINT` |

### Subir localmente em um comando

```bash
docker compose up --build
```

Com observabilidade completa (Prometheus + Grafana + Jaeger v2):

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://jaeger:4317 docker compose --profile observability up --build
```

| Recurso local | URL | Observação |
|---|---|---|
| Frontend | `http://localhost:4200` | SPA Angular 20.3 (acessa somente o API Gateway) |
| API Gateway | `http://localhost:8080` | Entrada única de todas as rotas `/api/*` |
| Estoque direto | `http://localhost:8081` | Diagnóstico local (`/health`, `/ready`, `/metrics`) |
| Faturamento direto | `http://localhost:8082` | Diagnóstico local (`/health`, `/ready`, `/metrics`) |
| RabbitMQ Management | `http://localhost:15672` | Console AMQP (`korpo` / `change-me-local`): exchanges, filas, retry e DLQ |
| Prometheus | `http://localhost:9090` | Perfil `observability`: APIs (`/metrics`) + `rabbitmq_prometheus` (`:15692`) |
| Grafana | `http://localhost:3000` | Perfil `observability`: dashboards provisionados + datasource Jaeger |
| Jaeger UI | `http://localhost:16686` | Perfil `observability`: distributed tracing ponta a ponta via OTLP |

Gerar JWT HS256 local para testes (recusa `NODE_ENV=production`):

```powershell
$JWT = (docker compose exec -T frontend node tools/generate-dev-jwt.mjs).Trim()
```

```bash
JWT="$(docker compose exec -T frontend node tools/generate-dev-jwt.mjs)"
```

## Rotas

Todas as rotas de negócio passam pelo gateway com `Authorization: Bearer <JWT>`. O gateway injeta `X-Gateway-Token` internamente; chamadas diretas ao backend apenas com JWT retornam `403`. Erros seguem RFC 7807 (`application/problem+json`) com `errorCode` e `correlationId`.

### API Gateway

| Método | Endpoint | Autenticação | Destino |
|---|---|---:|---|
| `GET` | `/health` | Não | Liveness do gateway |
| Vários | `/api/produtos` e `/api/produtos/*` | JWT | `estoque-service` (100 req/min/IP) |
| Vários | `/api/notas` e `/api/notas/*` | JWT | `faturamento-service` (100 req/min/IP) |
| `OPTIONS` | rotas `/api/*` | Não | Preflight CORS para origem permitida |

### Estoque (`estoque-service`)

| Método | Endpoint | Contrato principal |
|---|---|---|
| `GET` | `/health` | Liveness `200` (público) |
| `GET` | `/ready` | `200 ok/degraded` se PostgreSQL responde; `503` se PostgreSQL falha |
| `GET` | `/metrics` | Métricas Prometheus (`X-Gateway-Token`, sem JWT) |
| `POST` | `/api/produtos` | Cria `{ codigo, descricao, saldo }`, grava `estoque.produto.criado` no Outbox (`201`) |
| `GET` | `/api/produtos/{id}` | Busca produto ativo |
| `GET` | `/api/produtos?cursor=&limit=` | Paginação keyset por código (`1..100`) |
| `PUT` | `/api/produtos/{id}` | Altera detalhes com `expectedVersion` e grava `estoque.produto.atualizado` no Outbox |
| `PATCH` | `/api/produtos/{id}/saldo` | Debita `quantidade` com `expectedVersion` |
| `DELETE` | `/api/produtos/{id}?expectedVersion=N` | Soft delete com optimistic lock e grava `estoque.produto.removido` no Outbox (`204`) |
| `GET` | `/api/internal/auth/validate` | Subrequest do gateway (`204` para JWT válido) |

> Não existem endpoints HTTP internos entre microsserviços no `estoque-service`. Toda baixa originada pelo faturamento entra exclusivamente pela fila RabbitMQ `estoque.baixa.solicitada`.

### Faturamento (`faturamento-service`)

| Método | Endpoint | Contrato principal |
|---|---|---|
| `GET` | `/health` | Liveness `200` (público) |
| `GET` | `/ready` | `200 ok/degraded` se PostgreSQL responde; `503` se PostgreSQL falha |
| `GET` | `/metrics` | Métricas Prometheus (`X-Gateway-Token`, sem JWT) |
| `POST` | `/api/notas` | Cria nota `ABERTA` resolvendo metadados localmente na tabela CQRS `produtos_catalogo` (`201`) |
| `GET` | `/api/notas?cursor=&limit=` | Keyset por número decrescente (`1..100`) |
| `GET` | `/api/notas/{id}` | Busca nota e itens |
| `PUT` | `/api/notas/{id}` | Substitui itens enquanto `ABERTA` usando `produtos_catalogo` local |
| `DELETE` | `/api/notas/{id}` | Exclui nota `ABERTA` sem reserva ativa (`204`) |
| `POST` | `/api/notas/{id}/imprimir` | Exige `Idempotency-Key`; reserva claim e grava `faturamento.baixa.solicitada` no Outbox (**`202 Accepted`**, `Location: /api/notas/{id}/impressao`) |
| `POST` | `/api/notas/{id}/imprimir-async` | Alias idêntico a `/api/notas/{id}/imprimir` (`202 Accepted`) |
| `GET` | `/api/notas/{id}/impressao` | Consulta o status consolidado da Saga: `PENDENTE`, `PROCESSANDO`, `CONCLUIDA` ou `FALHA` (com `erroCodigo`/`erroMensagem`) |
| `GET` | `/api/internal/auth/validate` | Subrequest do gateway (`204` para JWT válido) |

## Mensageria assíncrona (RabbitMQ)

### Topologia completa de exchanges, filas, retries e DLQs

| Tipo | Nome | Binding / Responsabilidade |
|---|---|---|
| Exchange `topic` (durable) | `korpo.events` | Roteamento de comandos e eventos de domínio |
| Exchange `direct` (durable) | `korpo.retry` | Roteamento para filas de atraso com `x-message-ttl` |
| Exchange `direct` (durable) | `korpo.dlx` | Roteamento para Dead-Letter Queues |
| Fila principal | `faturamento.produtos.catalogo` | Bindings: `estoque.produto.criado`, `estoque.produto.atualizado`, `estoque.produto.removido` (mantém `produtos_catalogo` CQRS) |
| Fila principal | `estoque.baixa.solicitada` | Binding: `faturamento.baixa.solicitada` (executa baixa atômica no estoque) |
| Fila principal | `faturamento.baixa.resultado` | Bindings: `estoque.baixa.confirmada`, `estoque.baixa.rejeitada` (fecha nota ou grava rejeição) |
| Filas de retry | `<fila>.retry.1s`, `<fila>.retry.5s`, `<fila>.retry.30s` | Backoff exponencial escalonado (`1 s` → `5 s` → `30 s`) para falhas transitórias |
| Dead-Letter Queues | `<fila>.dlq` (3 DLQs) | Auditoria e reprocessamento seguro com `x-death-reason`, `x-original-routing-key` e `x-correlation-id` |

### Confiabilidade, resiliência, idempotência e escalabilidade

- **Zero dual write (Transactional Outbox):** eventos são gravados em `outbox_messages` na mesma transação ACID da mutação de negócio. O `OutboxPublisherWorker` usa `SELECT ... FOR UPDATE SKIP LOCKED`, `DeliveryMode = Persistent` e **Publisher Confirms**.
- **Idempotência em duas camadas:** deduplicação técnica por `message_id` na tabela `inbox_messages`, guarda de versão em `produtos_catalogo` para eventos fora de ordem e idempotência de negócio por `nf-impressao:{notaId}` em `idempotency_keys`.
- **Timeouts, Retry e DLQ:** timeout de `5 s` nas operações AMQP e `10 s` no consumidor; até 3 retries escalonados (`1 s`, `5 s`, `30 s`) para falhas transitórias; encaminhamento imediato à DLQ para *poison messages* (JSON/contrato inválido).
- **Escalabilidade horizontal (Competing Consumers + KEDA):** `BasicQos(prefetchCount: 10)` por réplica e autoscaling KEDA no Azure Container Apps baseado no tamanho das filas `estoque.baixa.solicitada`, `faturamento.baixa.resultado` e `faturamento.produtos.catalogo`.

### Teste manual de resiliência: parar o `estoque-service`

1. Suba a stack com observabilidade: `OTEL_EXPORTER_OTLP_ENDPOINT=http://jaeger:4317 docker compose --profile observability up --build -d`.
2. Crie um produto pelo gateway (`POST /api/produtos`) e aguarde ~1 s para o evento `estoque.produto.criado` sincronizar `produtos_catalogo` no `faturamento-db`.
3. Pare o serviço de estoque: `docker stop korp-estoque-service`.
4. Crie uma nota fiscal (`POST /api/notas`) e solicite a impressão (`POST /api/notas/{id}/imprimir` com `Idempotency-Key` e `X-Correlation-ID`):
   - **Criação funciona normalmente** (resolve o produto localmente em `produtos_catalogo`, sem depender do estoque online);
   - **Impressão responde imediatamente `202 Accepted`**, grava o comando no Outbox e publica na fila `estoque.baixa.solicitada`;
   - `GET /api/notas/{id}/impressao` retorna `statusImpressao: "PROCESSANDO"`.
5. Inicie novamente o estoque (`docker start korp-estoque-service`):
   - A fila `estoque.baixa.solicitada` é drenada automaticamente;
   - O estoque debita o saldo uma única vez e publica `estoque.baixa.confirmada`;
   - O faturamento fecha a nota (`FECHADA`) e `GET /api/notas/{id}/impressao` passa a retornar `statusImpressao: "CONCLUIDA"`;
   - No Jaeger (`http://localhost:16686`), o `traceId` W3C conecta ponta a ponta `faturamento-service` → `RabbitMQ` → `estoque-service` → `RabbitMQ` → `faturamento-service`.

## Solução completa na Microsoft Azure (100% pelo Portal — sem IaC)

Todo o provisionamento cloud é feito **diretamente pelo Portal da Azure (`https://portal.azure.com`)**, sem nenhum arquivo Bicep/Terraform no repositório. Todos os segredos de banco, cache, mensageria e autenticação ficam exclusivamente no **Azure Key Vault** (acessados pelos containers via **Managed Identity**), enquanto o GitHub Actions cuida apenas de compilar imagens no ACR, rodar os Migration Jobs, atualizar os Container Apps e publicar o SPA no Azure Static Web Apps.

### Sizing recomendado por ambiente

| Serviço Azure | Staging (`rg-korpo-staging`) | Produção (`rg-korpo-prod`) |
|---|---|---|
| Região principal | `Brazil South` (Static Web App em `East US 2`) | `Brazil South` (Static Web App em `East US 2`) |
| Container Apps (`estoque` / `faturamento`) | `0.25 vCPU / 0.5 GiB`, `min 1 / max 3`, KEDA RabbitMQ | `0.5 vCPU / 1 GiB`, `min 2 / max 10`, Zone Redundant + KEDA RabbitMQ |
| Container App (`api-gateway`) | `0.25 vCPU / 0.5 GiB`, `min 0 / max 2` | `0.25 vCPU / 0.5 GiB`, `min 2 / max 6` |
| RabbitMQ 4 (Container App interno) | `0.5 vCPU / 1 GiB` + Azure Files `10 GiB` (LRS) | `1.0 vCPU / 2 GiB` + Azure Files `50 GiB` (ZRS) — ou broker gerenciado `amqps://` |
| PostgreSQL Flexible Server 16 | `Burstable Standard_B1ms`, `32 GiB`, backup 7 dias | `General Purpose Standard_D2ds_v4`, `64 GiB`, HA Zone Redundant, backup 14 dias |
| Azure Cache for Redis | `Basic C0` (TLS 1.2) | `Standard C1` (TLS 1.2, SLA 99.9%) |
| Azure Container Registry | `Basic` | `Standard` |
| Observabilidade | Log Analytics (30 d) + Application Insights (OTLP) | Log Analytics (90 d) + Application Insights + Managed Prometheus + **Managed Grafana** |
| Azure Static Web Apps | `Free` | `Standard` |

### Passo a passo pelo Portal da Azure (`portal.azure.com`)

> Substitua `<env>` por `staging` ou `prod` e `<sufixo>` por 4–6 caracteres únicos em recursos de nome global (ACR, PostgreSQL, Redis, Storage e Key Vault).

#### 1. Resource Group e Rede Privada (Virtual Network)
1. Em **Resource groups → Create**, crie `rg-korpo-<env>` na região **Brazil South**.
2. Em **Virtual networks → Create** dentro de `rg-korpo-<env>`, crie `vnet-korpo-<env>` (`10.0.0.0/16`) com duas subnets na aba **IP addresses**:
   - `snet-aca`: `10.0.0.0/23` *(tamanho mínimo `/23` exigido pelo Container Apps)* → em **Subnet delegation**, selecione **`Microsoft.App/environments`**.
   - `snet-postgres`: `10.0.2.0/24` → em **Subnet delegation**, selecione **`Microsoft.DBforPostgreSQL/flexibleServers`**.

#### 2. Azure Container Registry (ACR)
1. Em **Container registries → Create**, crie `acrkorpo<env><sufixo>` (apenas letras minúsculas e números) em `rg-korpo-<env>` (`Brazil South`), SKU **Basic** (staging) ou **Standard** (prod).
2. Mantenha **Admin user: Disabled** (o pull de imagens será autenticado por Managed Identity).

#### 3. Azure Database for PostgreSQL – Flexible Server 16
1. Em **Azure Database for PostgreSQL → Create → Flexible server**, crie `pg-korpo-<env>-<sufixo>` em `rg-korpo-<env>` (`Brazil South`), versão **16** e SKU da tabela de sizing.
2. Na aba **Networking**, selecione **Private access (VNet Integration)** → `vnet-korpo-<env>` / `snet-postgres` *(o Portal cria automaticamente a Private DNS Zone `privatelink.postgres.database.azure.com`)*.
3. Após concluir o provisionamento, abra **Settings → Databases → Add** e crie os dois bancos isolados:
   - `estoque_db`
   - `faturamento_db`

#### 4. Azure Cache for Redis (soft dependency)
1. Em **Azure Cache for Redis → Create**, crie `redis-korpo-<env>-<sufixo>` em `rg-korpo-<env>` (`Brazil South`), SKU **Basic C0** (staging) ou **Standard C1** (prod).
2. Em **Advanced**, mantenha **Non-TLS port (6379): Disabled** e **Minimum TLS version: 1.2**.
3. Após criar, abra **Settings → Authentication / Access keys** e copie a **Primary connection string** (porta `:6380`, `ssl=True,abortConnect=False`).

#### 5. Storage Account e Azure File Share (persistência do RabbitMQ)
1. Em **Storage accounts → Create**, crie `stkorpo<env><sufixo>` (`Brazil South`, **Standard**, redundância **LRS** em staging ou **ZRS** em prod).
2. Em **Data storage → File shares → + File share**, crie `rabbitmq-data` (`10 GiB` em staging / `50 GiB` em prod).
3. Anote o **Storage account name** e a chave **key1** em **Security + networking → Access keys** (usados no Passo 8.1).

#### 6. Managed Identity e Azure Key Vault (RBAC)
1. Em **Managed Identities → Create**, crie a User-Assigned Managed Identity **`id-korpo-apps-<env>`** em `rg-korpo-<env>` (`Brazil South`).
2. Em **Key vaults → Create**, crie `kv-korpo-<env>-<sufixo>` em `rg-korpo-<env>` (`Brazil South`) com **Permission model: Azure role-based access control (RBAC)**.
3. Configure as atribuições RBAC (**Access control (IAM) → Add → Add role assignment**):
   - No **ACR (`acrkorpo...`)**: atribua **`AcrPull`** para a Managed Identity `id-korpo-apps-<env>`.
   - No **Key Vault (`kv-korpo...`)**: atribua **`Key Vault Secrets User`** para `id-korpo-apps-<env>` e **`Key Vault Secrets Officer`** para o seu usuário do Portal (para cadastrar os segredos abaixo).
4. No Key Vault, abra **Objects → Secrets → + Generate/Import** e cadastre exatamente estes 7 segredos:

| Nome do Secret no Key Vault | Valor esperado |
|---|---|
| `estoque-postgres-url` | `Host=<pg>.postgres.database.azure.com;Port=5432;Database=estoque_db;Username=<admin>;Password=<senha>;SSL Mode=Require;Trust Server Certificate=false` |
| `faturamento-postgres-url` | `Host=<pg>.postgres.database.azure.com;Port=5432;Database=faturamento_db;Username=<admin>;Password=<senha>;SSL Mode=Require;Trust Server Certificate=false` |
| `redis-url` | `<redis>.redis.cache.windows.net:6380,password=<chave>,ssl=True,abortConnect=False` |
| `rabbitmq-password` | `<senha-forte-rabbitmq>` |
| `rabbitmq-url` | `amqp://korpo:<senha-forte-rabbitmq>@ca-korpo-rabbitmq-<env>:5672/` *(ou `amqps://user:pass@host/vhost` se usar broker gerenciado externo)* |
| `jwt-secret` | Segredo aleatório com no mínimo 32 caracteres |
| `gateway-service-token` | Segredo aleatório com no mínimo 32 caracteres |

#### 7. Observabilidade (Log Analytics, Application Insights e Grafana)
1. Em **Log Analytics workspaces → Create**, crie `law-korpo-<env>` em `rg-korpo-<env>` (`Brazil South`).
2. Em **Application Insights → Create**, crie `appi-korpo-<env>` (`Brazil South`, modo **Workspace-based** apontando para `law-korpo-<env>`).
3. *(Opcional em produção)* Crie um **Azure Monitor workspace** (Managed Prometheus) e uma instância de **Azure Managed Grafana** para dashboards e alertas.

#### 8. Container Apps Environment, RabbitMQ, Migration Jobs e Microsserviços

##### 8.1 Container Apps Environment (`cae-korpo-<env>`)
1. Em **Container Apps Environments → Create**, crie `cae-korpo-<env>` em `rg-korpo-<env>` (`Brazil South`).
2. Na aba **Networking**, selecione **Use your own virtual network: Yes** → `vnet-korpo-<env>` / `snet-aca`.
3. Na aba **Monitoring**, selecione **Logs destination: Log Analytics** → `law-korpo-<env>`.
4. Após criar o environment:
   - Abra **Settings → Azure Files → Add**, informe nome `rabbitmq-data`, o **Storage account name**, a **key1** (Passo 5), o File share `rabbitmq-data` e **Access mode: Read/Write**.
   - *(Recomendado para traces W3C)* Abra **Monitoring → OpenTelemetry data** e habilite o agente OTLP gerenciado apontando para o **Application Insights (`appi-korpo-<env>`)** — as APIs já exportam traces/métricas OpenTelemetry sem SDK proprietário.

##### 8.2 Primeira carga das imagens no ACR
Antes de criar os Jobs e Container Apps que apontam para o ACR, publique a imagem inicial de cada serviço usando o **Azure Cloud Shell** (ícone `>_` no topo do Portal) ou o terminal local com `az login`:

```bash
az acr build --registry <ACR_NAME> --image estoque-service:latest ./estoque-service
az acr build --registry <ACR_NAME> --image faturamento-service:latest ./faturamento-service
az acr build --registry <ACR_NAME> --image api-gateway:latest ./api-gateway
```

##### 8.3 RabbitMQ 4 interno (`ca-korpo-rabbitmq-<env>`)
*(Pule este item se optar por broker externo `amqps://` no secret `rabbitmq-url`.)*
1. Em **Container Apps → Create**, crie `ca-korpo-rabbitmq-<env>` no environment `cae-korpo-<env>`.
2. Em **Container**, selecione **Docker Hub / public registry**, imagem **`rabbitmq:4-management-alpine`**, recursos `0.5 vCPU / 1 GiB` (staging) ou `1.0 vCPU / 2 GiB` (prod).
3. Em **Ingress**: habilite **Ingress**, escolha **Limited to Container Apps Environment (Internal)**, **Ingress type: TCP**, **Target port: `5672`** e **Exposed port: `5672`**.
4. Após criar, ajuste no menu lateral do app:
   - **Security → Identity → User assigned → Add:** associe `id-korpo-apps-<env>`.
   - **Settings → Secrets → Add:** crie `rabbitmq-password` como **Key Vault reference** apontando para o secret `rabbitmq-password` usando a identidade `id-korpo-apps-<env>`.
   - **Application → Containers → Edit and deploy:**
     - **Environment variables:** `RABBITMQ_DEFAULT_USER=korpo`, `RABBITMQ_DEFAULT_VHOST=/`, `RABBITMQ_DEFAULT_PASS` → *Reference a secret* `rabbitmq-password`.
     - **Volumes:** adicione volume Azure File `rabbitmq-data` e faça o **Volume mount** no caminho `/var/lib/rabbitmq`.
   - **Application → Scale:** fixe **Min replicas = `1`** e **Max replicas = `1`**.

##### 8.4 Migration Jobs (`job-korpo-estoque-migrations-<env>` e `job-korpo-faturamento-migrations-<env>`)
Em **Container Apps Jobs → Create**, crie dois jobs **Manual** no `cae-korpo-<env>` (`Replica timeout: 300s`, `Retry limit: 0`), ambos com Identity `id-korpo-apps-<env>` e pull do seu ACR autenticado via Managed Identity:

| Job | Imagem no ACR | Command override | Arguments | Secret (Key Vault) | Variável de ambiente |
|---|---|---|---|---|---|
| `job-korpo-estoque-migrations-<env>` | `<acr>.azurecr.io/estoque-service:latest` | `/app/migrations/Estoque.Migrations` | `up` | `estoque-postgres-url` | `ESTOQUE_MIGRATION_DATABASE_URL` → secret |
| `job-korpo-faturamento-migrations-<env>` | `<acr>.azurecr.io/faturamento-service:latest` | `/app/migrations/Faturamento.Migrations` | `up` | `faturamento-postgres-url` | `FATURAMENTO_MIGRATION_DATABASE_URL` → secret |

Clique em **Run now** em cada job e confirme status **Succeeded** na aba **Execution history** antes de iniciar as APIs.

##### 8.5 Microsserviços (`ca-korpo-estoque-<env>` e `ca-korpo-faturamento-<env>`)
Em **Container Apps → Create**, crie `ca-korpo-estoque-<env>` (imagem `estoque-service:latest`) e `ca-korpo-faturamento-<env>` (imagem `faturamento-service:latest`) no `cae-korpo-<env>`, ambos com Identity `id-korpo-apps-<env>` e pull do ACR via Managed Identity:

1. **Ingress (importante):** **Enabled** → **Limited to Container Apps Environment (Internal)** → **HTTP** → **Target port: `8080`** → **marque `Allow insecure connections`** *(necessário para o nginx do gateway encaminhar via HTTP interno `:80` dentro da VNet sem redirecionamento 301)*.
2. **Secrets (Key Vault references com `id-korpo-apps-<env>`):**
   - `postgres-url` (apontando para `estoque-postgres-url` no estoque e `faturamento-postgres-url` no faturamento)
   - `redis-url`, `rabbitmq-url`, `jwt-secret`, `gateway-service-token`
3. **Variáveis de ambiente** (em ambos os apps):
   - `ASPNETCORE_ENVIRONMENT=Production`, `ASPNETCORE_URLS=http://+:8080`
   - `ConnectionStrings__Postgres` → secret `postgres-url`
   - `Redis__ConnectionString` → secret `redis-url`
   - `RabbitMq__ConnectionString` → secret `rabbitmq-url`
   - `RabbitMq__Enabled=true`, `RabbitMq__PrefetchCount=10`, `RabbitMq__ConsumerTimeoutSeconds=10`, `RabbitMq__MaxRetries=3`
   - `Jwt__Secret` → secret `jwt-secret`, `Jwt__Issuer=korpo-auth`, `Jwt__Audience=korpo-services`
   - `GATEWAY_SERVICE_TOKEN` → secret `gateway-service-token`
   - `Cors__AllowedOrigins__0=https://<hostname-do-static-web-app>` *(preencha após o Passo 9)*
4. **Health probes (Application → Containers → Health probes):**
   - **Liveness:** HTTP `GET /health` na porta `8080`
   - **Readiness:** HTTP `GET /ready` na porta `8080`
5. **Scale + KEDA RabbitMQ (Application → Scale → Add scale rule → Custom):**
   - Em `ca-korpo-estoque-<env>`: `min 1 / max 3` (staging) ou `min 2 / max 10` (prod) + regra tipo **`rabbitmq`** com metadata `queueName=estoque.baixa.solicitada`, `mode=QueueLength`, `value=20` e autenticação `host` → secret `rabbitmq-url`.
   - Em `ca-korpo-faturamento-<env>`: `min 1 / max 3` (staging) ou `min 2 / max 10` (prod) + duas regras tipo **`rabbitmq`**: `faturamento.baixa.resultado` (`value=20`) e `faturamento.produtos.catalogo` (`value=50`), ambas com `mode=QueueLength` e auth `host` → secret `rabbitmq-url`.

##### 8.6 API Gateway (`ca-korpo-gateway-<env>`)
Em **Container Apps → Create**, crie `ca-korpo-gateway-<env>` (imagem `api-gateway:latest`) no `cae-korpo-<env>`, com Identity `id-korpo-apps-<env>` e pull do ACR via Managed Identity:

1. **Ingress:** **Enabled** → **Accepting traffic from anywhere (External)** → **HTTP** → **Target port: `8080`** → mantenha **`Allow insecure connections` desmarcado** *(força HTTPS TLS 1.2+ público)*.
2. **Secret (Key Vault reference):** `gateway-service-token`.
3. **Variáveis de ambiente:**
   - `ESTOQUE_UPSTREAM=ca-korpo-estoque-<env>:80`
   - `FATURAMENTO_UPSTREAM=ca-korpo-faturamento-<env>:80`
   - `NGINX_RESOLVER=168.63.129.16` *(DNS interno da Microsoft Azure)*
   - `GATEWAY_SERVICE_TOKEN` → secret `gateway-service-token`
   - `CORS_ALLOWED_ORIGIN=https://<hostname-do-static-web-app>` *(preencha após o Passo 9)*
4. **Health probes:** Liveness e Readiness HTTP `GET /health` na porta `8080`.

#### 9. Azure Static Web Apps (Frontend Angular 20.3)
1. Em **Static Web Apps → Create**, crie `swa-korpo-<env>` em `rg-korpo-<env>`, região **`East US 2`** *(Static Web Apps não é ofertado em Brazil South, mas entrega via CDN global)*, plano **Free** (staging) ou **Standard** (prod), **Deployment source: Other**.
2. Após criar, copie o **URL** (`https://<nome>.azurestaticapps.net`) e atualize:
   - `CORS_ALLOWED_ORIGIN` no `ca-korpo-gateway-<env>`
   - `Cors__AllowedOrigins__0` em `ca-korpo-estoque-<env>` e `ca-korpo-faturamento-<env>`
3. Em **Overview → Manage deployment token**, copie o token (será o secret `AZURE_SWA_DEPLOYMENT_TOKEN` no Passo 10).

#### 10. Conectar o GitHub Actions via Azure OIDC (Deploy contínuo sem senhas de banco)
Os workflows [`cd-staging.yml`](.github/workflows/cd-staging.yml) e [`cd-prod.yml`](.github/workflows/cd-prod.yml) usam **OpenID Connect (OIDC)** com `azure/login@v2` (zero `client_secret` expirável e zero senhas de PostgreSQL/Redis/RabbitMQ no GitHub):

1. No Portal, abra **Microsoft Entra ID → App registrations → + New registration** (ex.: `gh-korpo-deploy`). Anote **Application (client) ID**, **Directory (tenant) ID** e seu **Subscription ID**.
2. No App Registration, abra **Certificates & secrets → Federated credentials → + Add credential → GitHub Actions deploying Azure resources**:
   - Crie uma credencial para **Entity type: Environment**, nome **`staging`** (informando sua org/usuário e repositório GitHub).
   - Crie uma segunda credencial para **Entity type: Environment**, nome **`production`**.
3. No Resource Group (`rg-korpo-staging` e `rg-korpo-prod`), abra **Access control (IAM) → Add → Add role assignment** e atribua o papel **`Contributor`** ao App Registration `gh-korpo-deploy`.
4. No GitHub (**Settings → Environments → `staging` e `production`**), cadastre os mesmos nomes em cada environment com os valores do respectivo ambiente:

| Tipo no GitHub Environment | Nome | Origem no Portal da Azure |
|---|---|---|
| Secret | `AZURE_CLIENT_ID` | Application (client) ID do App Registration |
| Secret | `AZURE_TENANT_ID` | Directory (tenant) ID do Microsoft Entra ID |
| Secret | `AZURE_SUBSCRIPTION_ID` | Subscription ID da assinatura Azure |
| Secret | `AZURE_SWA_DEPLOYMENT_TOKEN` | Static Web App → *Manage deployment token* |
| Secret | `JWT_SECRET` | Mesmo valor do secret `jwt-secret` no Key Vault (usado só no smoke test pós-deploy) |
| Variable | `AZURE_RESOURCE_GROUP` | Ex.: `rg-korpo-staging` / `rg-korpo-prod` |
| Variable | `AZURE_ACR_NAME` | Nome curto do ACR (sem `.azurecr.io`) |
| Variable | `AZURE_ESTOQUE_MIGRATION_JOB` | Ex.: `job-korpo-estoque-migrations-staging` |
| Variable | `AZURE_FATURAMENTO_MIGRATION_JOB` | Ex.: `job-korpo-faturamento-migrations-staging` |
| Variable | `AZURE_ESTOQUE_APP_NAME` | Ex.: `ca-korpo-estoque-staging` |
| Variable | `AZURE_FATURAMENTO_APP_NAME` | Ex.: `ca-korpo-faturamento-staging` |
| Variable | `AZURE_GATEWAY_APP_NAME` | Ex.: `ca-korpo-gateway-staging` |
| Variable | `AZURE_STATIC_WEB_APP_NAME` | Ex.: `swa-korpo-staging` |

5. **Executar o deploy pelo GitHub Actions:**
   - **Staging:** abra **Actions → CD Staging (Azure) → Run workflow**.
   - **Produção:** abra **Actions → CD - Production (Azure) → Run workflow**, informe um `commit_sha` de `main` já verde no `ci.yml` e digite exatamente `DEPLOY`.

### Observabilidade na Azure

- **Logs JSON centralizados:** todos os containers enviam stdout JSON (com `CorrelationId`, `TraceId`, `MessageId`, `Queue`, `RoutingKey`) para o **Log Analytics Workspace** (`ContainerAppConsoleLogs_CL`).
- **Traces e APM:** o agente OpenTelemetry do Container Apps Environment envia traces W3C (`Korp.Messaging`, ASP.NET Core e Npgsql) para o **Application Insights**, ou diretamente para qualquer collector configurado em `OTEL_EXPORTER_OTLP_ENDPOINT`.
- **Métricas & Dashboards:** `/metrics` expõe contadores e histogramas Prometheus (`Korp.Messaging`, `Npgsql`, ASP.NET Core), integrável ao **Azure Monitor Workspace (Managed Prometheus)** e **Azure Managed Grafana**.

## Automação

- [`ci.yml`](.github/workflows/ci.yml): `dotnet format --verify-no-changes`, Angular ESLint, testes unitários e de integração com PostgreSQL 16, Redis 7 e RabbitMQ 4, gates de cobertura de 80% (.NET e Angular), build das 4 imagens Docker e Trivy bloqueante com SARIF;
- [`security-weekly.yml`](.github/workflows/security-weekly.yml): varredura semanal de repositório e imagens;
- [`cd-staging.yml`](.github/workflows/cd-staging.yml) e [`cd-prod.yml`](.github/workflows/cd-prod.yml): deploy automatizado nos recursos criados pelo Portal da Azure via OIDC, ACR, Migration Jobs, atualização de Container Apps e Static Web Apps com smoke test pós-deploy.

## Documentação técnica

Decisões arquiteturais, Clean Code, CQRS, Saga assíncrona 100% RabbitMQ, EF Core Migrations, concorrência, idempotência, observabilidade, infraestrutura Microsoft Azure, SPOFs e matriz de trade-offs estão detalhados em [TECHNICAL_DETAILS.md](TECHNICAL_DETAILS.md).
