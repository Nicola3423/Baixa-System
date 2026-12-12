# Korpo — Sistema de Notas Fiscais

Monorepo de um sistema distribuído de estoque e faturamento. A stack efetiva é Angular 20.3 no frontend e ASP.NET Core 8 nos dois microsserviços, com API Gateway nginx, bancos PostgreSQL independentes, Redis como dependência opcional, EF Core Migrations, comunicação HTTP síncrona resiliente (Polly), mensageria assíncrona (RabbitMQ com Transactional Outbox/Inbox, retry, timeouts e DLQ) e observabilidade completa (logs JSON, OpenTelemetry, Prometheus, Grafana e Jaeger).

> Estado do cloud em 16/08/2026: os arquivos de Fly.io, Vercel e GitHub Actions estão preparados, mas nenhum deploy está ativo. Os três hosts Fly configurados não resolvem DNS e a origem Vercel prevista retorna `404`. Os endereços da seção [Cloud e produção](#cloud-e-produção) são alvos de configuração, não URLs publicadas.

> Estado da evolução de mensageria e tracing: o núcleo síncrono (HTTP + Polly, idempotência PostgreSQL, EF Core Migrations, OpenTelemetry, Prometheus e Grafana base) já está implementado e validado no código. A camada híbrida de **mensageria assíncrona com RabbitMQ** (`Outbox/Inbox`, `POST /api/notas/{id}/imprimir-async`, retry com backoff/DLQ e reconciliação) e a **evolução de observabilidade** (Jaeger OTLP local, propagação W3C nas filas, `rabbitmq_prometheus` e painéis de mensageria no Grafana) estão documentadas neste README e em [TECHNICAL_DETAILS.md](TECHNICAL_DETAILS.md) como **especificação alvo aprovada** para a implementação no código na etapa seguinte.

## Arquitetura

### Ambiente local

```text
                         http://localhost:4200
┌─────────┐              ┌──────────────────────────┐
│ Browser │─────────────►│ Angular 20.3             │
└────┬────┘              │ dev server com hot reload│
     │                   └──────────────────────────┘
     │ API: http://localhost:8080
     ▼
┌──────────────────────────────────────────────────────────────────────┐
│ nginx API Gateway :8080                                              │
│ JWT │ CORS │ 100 req/min/IP │ correlation ID │ headers de segurança │
└──────────────┬──────────────────────────────────┬────────────────────┘
               │ /api/produtos                   │ /api/notas
               ▼                                  ▼
      ┌───────────────────┐  HTTP síncrono Polly ┌──────────────────────┐
      │ estoque-service   │◄─────────────────────│ faturamento-service  │
      │ ASP.NET Core 8    │  (resolver/baixa)    │ ASP.NET Core 8       │
      │ :8081             │                      │ :8082                │
      └────┬─────────┬────┘                      └────┬────────────┬────┘
           │         │     AMQP (Outbox/Inbox/DLQ)    │            │
           │         └─────────►┌──────────────────┐◄─┘            │
           │                    │ RabbitMQ 4       │               │
           │                    │ :5672 / UI:15672 │               │
           │                    │ metrics :15692   │               │
           │                    └──────────────────┘               │
           ▼                                                       ▼
      ┌───────────────────┐                               ┌──────────────────────┐
      │ PostgreSQL 16     │                               │ PostgreSQL 16        │
      │ estoque_db :5433  │                               │ faturamento_db :5434 │
      │ + outbox/inbox    │                               │ + outbox/inbox       │
      └─────────┬─────────┘                               └──────────┬───────────┘
                └───────────────────────┬────────────────────────────┘
                                        ▼
                                  ┌───────────┐
                                  │ Redis 7   │
                                  │ :6379     │
                                  └───────────┘

Perfil opcional (--profile observability):
  estoque-service + faturamento-service + rabbitmq ──► Prometheus :9090 ──► Grafana :3000
  estoque-service + faturamento-service (OTLP/W3C) ──► Jaeger     :16686 (:4317/:4318)

O runner de EF Core Migrations roda antes de cada API. Não existem chaves estrangeiras entre
bancos de microsserviços; o faturamento guarda snapshots de código/descrição e a comunicação
entre serviços combina HTTP síncrono resiliente com mensageria assíncrona via RabbitMQ.
```

O `docker-compose.override.yml` é carregado automaticamente e seleciona o target de desenvolvimento do frontend. Para uma execução local semelhante à produção, sem o override e com nginx servindo a SPA, use `docker compose -f docker-compose.yml up --build`.

### Arquitetura cloud preparada

```text
┌─────────┐        HTTPS         ┌────────────────────────┐
│ Browser │─────────────────────►│ Vercel                 │
└────┬────┘                      │ Angular SPA            │
     │                           └────────────────────────┘
     │ HTTPS: somente o gateway é usado pela SPA
     ▼
┌──────────────────────────────────────────────────────────┐
│ Fly.io — API Gateway nginx                               │
│ JWT │ rate limit │ CORS allowlist │ TLS no Fly Proxy    │
└──────────────────┬───────────────────────┬───────────────┘
                   │ rede privada Fly      │ rede privada Fly
                   ▼                       ▼
          ┌──────────────────┐  HTTP  ┌───────────────────────┐
          │ estoque-service  │◄───────│ faturamento-service   │
          │ Fly.io / min 1   │        │ Fly.io + Polly / min 1│
          └────┬─────────┬───┘        └────┬──────────────┬───┘
               │         │   AMQPS (TLS)   │              │
               │         └►┌─────────────┐◄┘              │
               │           │ RabbitMQ    │                │
               │           │ gerenciado  │                │
               │           │ Outbox/DLQ  │                │
               │           └─────────────┘                │
               ▼                                          ▼
          ┌──────────────────┐                    ┌───────────────────────┐
          │ Neon PostgreSQL  │                    │ Neon PostgreSQL       │
          │ estoque / pool 5 │                    │ faturamento / pool 5  │
          └────────┬─────────┘                    └──────────┬────────────┘
                   └────────────────────┬────────────────────┘
                                        ▼
                                 ┌───────────────┐
                                 │ Upstash Redis │
                                 │ soft dependency│
                                 └───────────────┘

GitHub Actions: CI verde em main (ci.yml)
                staging sob demanda (workflow_dispatch em cd-staging.yml) + smoke
                promoção manual (SHA + DEPLOY) → produção na ordem:
                estoque + /ready → faturamento + /ready
                → gateway + /health → Vercel + smoke test
```

Os serviços são stateless quanto a sessão e estado de negócio. Idempotência e tabelas de Outbox/Inbox ficam no PostgreSQL; o circuit breaker é estado operacional por processo. O faturamento usa os endereços privados `.internal` para chamadas síncronas e apresenta `JWT + X-Service-Token` aos endpoints internos do estoque; eventos e comandos assíncronos trafegam pelo RabbitMQ com mensagens persistentes, confirmação de publicação (*publisher confirms*) e reconhecimento manual (*ACK*). Nas rotas de negócio, o gateway substitui qualquer `X-Gateway-Token` recebido do cliente pelo segredo interno e as APIs exigem simultaneamente esse token e um JWT válido; assim, conhecer o host público de um backend não permite contornar CORS/rate limit. O mesmo token protege `/metrics`. `/health`, `/ready` e a validação de JWT usada pelo `auth_request` permanecem sem essa credencial de gateway. O nginx re-resolve os upstreams por DNS a cada 10 segundos, em vez de congelar o IP obtido no startup.

> Custo cloud: a premissa “Fly.io free tier” do enunciado está desatualizada. Em 16/08/2026, a Fly informa que novas organizações recebem apenas um trial limitado (até 2 horas de VM ou 7 dias) e depois precisam de billing; allowances gratuitas são legadas. Estoque e faturamento mantêm `min_machines_running=1`, porque o endereço privado `.internal` não acorda uma máquina parada, portanto geram custo contínuo. O gateway público pode ficar em `0` e ser acordado pelo Fly Proxy. Consulte [Free Trial](https://fly.io/docs/about/free-trial/) e [Pricing](https://fly.io/docs/about/pricing/). Os tiers de Neon, Upstash, RabbitMQ gerenciado (ex.: CloudAMQP/LavinMQ) e Vercel têm regras próprias.

## Stack efetiva

| Camada | Tecnologia |
|---|---|
| Frontend | Angular 20.3 standalone, Angular Material/CDK 20.2, RxJS 7.8, Reactive Forms |
| Gateway | nginx, `auth_request`, credencial gateway→API, CORS explícito e rate limiting |
| APIs | .NET 8, ASP.NET Core Controllers, JWT Bearer, Problem Details |
| Persistência | PostgreSQL 16, EF Core 8 nos dois serviços e Npgsql 8.0.9 como provider/pool |
| Pool | `NpgsqlDataSource` singleton, `MinPoolSize=0`, `MaxPoolSize=5` por processo |
| Migrações | EF Core Migrations 8 executado por runner separado do startup das réplicas |
| Mensageria *(alvo)* | RabbitMQ 4, `RabbitMQ.Client` nativo (API async), Transactional Outbox/Inbox no PostgreSQL, Publisher Confirms, ACK manual, Retry com TTL e DLQ |
| Redis | StackExchange.Redis 2.8.24; readiness degradada se indisponível |
| Resiliência | Polly 8.7.0 (timeout, retry exponencial e circuit breaker HTTP) + timeouts, retry escalonado (`1s`/`5s`/`30s`), DLQ e reconciliação via Outbox na mensageria |
| Observabilidade | logs JSON estruturados, `X-Correlation-ID`, OpenTelemetry (`ActivitySource` + W3C `traceparent` em HTTP e AMQP), Prometheus (`rabbitmq_prometheus` + `/metrics`), Grafana e Jaeger (OTLP local) |
| Containers | Docker multi-stage, runtime `aspnet:8.0-noble` com pacotes de segurança atualizados, `nginx:1.30-alpine` e usuário não-root (UID 10001 / `nginx`) |

O frontend nasceu no scaffold Angular 17, mas foi atualizado porque a árvore antiga apresentava 10 vulnerabilidades `HIGH` sem correção segura dentro daquela major; o requisito aceita Angular 17+. A versão final fixa Angular `20.3.36`, CLI/build `20.3.43`, Material/CDK `20.2.14`, Angular ESLint `20.7.0`, ESLint `9.39.5` em flat config e TypeScript `5.9.3`. A auditoria de dependências de produção (`npm audit --omit=dev`) retorna zero vulnerabilidades.

Validação frontend final: lint aprovado, `70/70` testes, cobertura global de `97,88%` em linhas (`416/425`), `90,57%` em branches (`173/191`), `100%` em funções (`165/165`) e builds `production`, `staging` e `docker` aprovados (sem segredo/banner de desenvolvimento nos bundles publicados). Esses são resultados locais; não significam que um workflow remoto ou deploy tenha sido executado.

Validação backend: builds Release sem warnings e `142/142` testes aprovados (`69` estoque e `73` faturamento), incluindo `24` cenários PostgreSQL reais na validação do schema; somente o probe Redis local ficou condicionado porque o daemon Docker estava desligado. A cobertura combinada das linhas de produção ficou em `81,22%` (`3252/4004`), acima do gate de 80%. Após a conversão, o `dotnet-ef` descobriu os `13` migrations de estoque e `20` de faturamento, gerou os scripts e confirmou ambos os model snapshots sem mudanças pendentes. O CI executa `up` idempotente, rollback completo e novo `up` em PostgreSQL 16.

## Execução local

### Pré-requisitos

- Docker Desktop ou Docker Engine com Compose v2;
- portas `3000`, `4200`, `4317`, `4318`, `5433`, `5434`, `5672`, `6379`, `8080`, `8081`, `8082`, `9090`, `15672` e `16686` livres — `3000`/`4317`/`4318`/`9090`/`16686` só no perfil de observabilidade;
- um JWT HS256 válido para as rotas de negócio. O repositório inclui um gerador restrito a desenvolvimento/CI, nunca ao runtime publicado; produção continua dependendo de um IdP externo;
- apenas para executar fora de containers: .NET SDK 8 e Node.js 20.19 ou superior. Não há código Go neste repositório.

### Variáveis de ambiente

Os defaults do Compose são exclusivos para desenvolvimento. Para personalizar, copie `.env.example` para `.env`. Nunca reutilize os valores de exemplo em produção.

| Grupo | Variáveis principais |
|---|---|
| PostgreSQL | `POSTGRES_USER`, `POSTGRES_PASSWORD`, `ESTOQUE_DATABASE_URL`, `FATURAMENTO_DATABASE_URL` |
| Migrações | `ESTOQUE_MIGRATION_DATABASE_URL`, `FATURAMENTO_MIGRATION_DATABASE_URL` — use host Neon direto, sem `-pooler` |
| Segurança | `JWT_SECRET`, `JWT_ISSUER`, `JWT_AUDIENCE`, `ESTOQUE_SERVICE_TOKEN`, `GATEWAY_SERVICE_TOKEN`, `CORS_ALLOWED_ORIGIN` |
| Dependências | `REDIS_URL`, `ESTOQUE_SERVICE_URL` |
| Mensageria *(alvo)* | `RABBITMQ_URL`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `RABBITMQ_VHOST`, `RABBITMQ_ENABLED`, `RABBITMQ_PREFETCH_COUNT`, `RABBITMQ_CONSUMER_TIMEOUT_SECONDS`, `RABBITMQ_MAX_RETRIES` |
| Observabilidade | `GRAFANA_ADMIN_USER`, `GRAFANA_ADMIN_PASSWORD`, `OTEL_EXPORTER_OTLP_ENDPOINT` (aponta para Jaeger `:4317` no perfil `observability` ou collector externo) |

Consulte o contrato completo e os exemplos em [`.env.example`](.env.example).

### Um comando

```bash
docker-compose up --build
```

Equivalente no Compose v2:

```bash
docker compose up --build
```

O comando sobe dois PostgreSQL, Redis, RabbitMQ *(após implementação da etapa de código)*, dois jobs de migração, as APIs, o gateway e o frontend com hot reload. Aguarde os migradores terminarem com código `0`. A SPA acessa somente `http://localhost:8080`; não há chamada direta do navegador aos microsserviços.

Os jobs executam EF Core Migrations por meio dos projetos `Estoque.Migrations` e `Faturamento.Migrations`. Para inspecionar ou criar uma migration fora dos containers, restaure a ferramenta versionada com `dotnet tool restore` e use `dotnet ef migrations list/add --project <serviço>/migrations --context <DbContext>`. A aplicação em ambientes compartilhados deve continuar usando os runners `up`, pois eles mantêm advisory lock, conexão direta de DDL e adoção segura do histórico anterior.

| Recurso local | URL | Observação |
|---|---|---|
| Frontend | `http://localhost:4200` | Cole no login um JWT fornecido pelo IdP ou gerado localmente conforme abaixo |
| API Gateway | `http://localhost:8080` | Entrada de todas as rotas de negócio |
| Estoque direto | `http://localhost:8081` | Diagnóstico local, não usado pela SPA |
| Faturamento direto | `http://localhost:8082` | Diagnóstico local, não usado pela SPA |
| RabbitMQ Management *(alvo)* | `http://localhost:15672` | Console AMQP para inspecionar exchanges, filas, retry queues e DLQs |
| Liveness | `http://localhost:8081/health`, `http://localhost:8082/health` | Não consulta dependências |
| Readiness | `http://localhost:8081/ready`, `http://localhost:8082/ready` | PostgreSQL obrigatório; Redis e RabbitMQ *(alvo)* degradam com `200 degraded` |
| Métricas | `http://localhost:8081/metrics`, `http://localhost:8082/metrics` | Exigem `X-Gateway-Token`; o Prometheus do profile recebe o segredo por config do Compose |
| Prometheus | `http://localhost:9090` | Perfil `observability`; coleta `/metrics` das APIs e `rabbitmq_prometheus` (`:15692`) |
| Grafana | `http://localhost:3000` | Perfil `observability`; dashboards provisionados de APIs, circuit breaker e mensageria |
| Jaeger UI *(alvo)* | `http://localhost:16686` | Perfil `observability`; traces distribuídos OTLP ponta a ponta (HTTP + PostgreSQL + RabbitMQ) |

Para desenvolvimento, gere um token HS256 de duas horas com os mesmos `JWT_SECRET`, issuer e audience do Compose:

```powershell
$JWT = (docker compose exec -T frontend node tools/generate-dev-jwt.mjs).Trim()
```

Em Bash:

```bash
JWT="$(docker compose exec -T frontend node tools/generate-dev-jwt.mjs)"
```

O script recusa execução com `NODE_ENV=production`; ele existe apenas para onboarding/testes locais e smoke de CI/CD, não substitui um provedor de identidade e não entra no runtime nginx publicado.

Observabilidade opcional:

```bash
docker compose --profile observability up --build
```

Prometheus fica em `http://localhost:9090`, Grafana em `http://localhost:3000` e Jaeger UI em `http://localhost:16686` *(após implementação da etapa de código)*. Os dashboards provisionados mostram disponibilidade, p99 HTTP, taxa 5xx, retries/transições e estado do circuit breaker, além de métricas de RabbitMQ, profundidade de filas, backlog de Outbox, taxa de consumo/retry e DLQ. As credenciais locais estão em `.env.example` e devem ser trocadas fora do desenvolvimento.

## Rotas

Todas as rotas de negócio entram pelo gateway e exigem `Authorization: Bearer <JWT>`. Entre gateway e API, o nginx acrescenta `X-Gateway-Token`; uma chamada direta ao backend apenas com JWT recebe `403`. O cliente nunca deve enviar nem conhecer esse segredo. `X-Correlation-ID` é opcional; o gateway e as APIs aceitam somente 1–128 caracteres seguros ou geram outro valor. Erros seguem RFC 7807 (`application/problem+json`): as APIs acrescentam `errorCode` e `correlationId`; os erros de borda do gateway acrescentam o correlation ID.

### API Gateway

| Método | Endpoint | Autenticação | Destino/descrição |
|---|---|---:|---|
| `GET` | `/health` | Não | Liveness do gateway |
| Vários | `/api/produtos` e `/api/produtos/*` | JWT | `estoque-service`; limite de 100 req/min/IP |
| Vários | `/api/notas` e `/api/notas/*` | JWT | `faturamento-service`; limite de 100 req/min/IP |
| `OPTIONS` | rotas `/api/*` | Não | Preflight CORS para a origem explicitamente permitida |

O gateway valida o Bearer token no backend responsável por cada domínio. Assim, parar o estoque não impede a autenticação de `/api/notas` antes que o próprio faturamento execute retry/circuit breaker.

### Estoque

| Método | Endpoint | Contrato principal |
|---|---|---|
| `GET` | `/health` | Liveness `200`; público |
| `GET` | `/ready` | `200 ok/degraded` se DB responde; `503` se PostgreSQL falha |
| `GET` | `/metrics` | Métricas Prometheus; exige `X-Gateway-Token`, sem JWT |
| `POST` | `/api/produtos` | Cria `{ codigo, descricao, saldo }`; `201` |
| `GET` | `/api/produtos/{id}` | Busca somente produto ativo |
| `GET` | `/api/produtos?cursor=&limit=` | Keyset por código; limite de 1 a 100; `{ items, nextCursor, hasMore }` |
| `PUT` | `/api/produtos/{id}` | Altera código/descrição com `expectedVersion` |
| `PATCH` | `/api/produtos/{id}/saldo` | Debita `quantidade` com `expectedVersion`; nunca deixa saldo negativo |
| `DELETE` | `/api/produtos/{id}?expectedVersion=N` | Soft delete com optimistic lock; `204` |
| `POST` | `/api/internal/estoque/baixas` | Baixa atômica em lote; somente faturamento; exige JWT, `X-Service-Token` e `Idempotency-Key` |
| `POST` | `/api/internal/produtos/resolver` | Resolve em lote somente produtos ativos; exige JWT e `X-Service-Token` do faturamento |
| `GET` | `/api/internal/auth/validate` | Subrequest do gateway; `204` para JWT válido; não exige `X-Gateway-Token` |

Os endpoints internos de baixa e resolução não são roteados ao browser pelo gateway. O payload da baixa é:

```json
{
  "operacaoId": "22222222-2222-4222-8222-222222222222",
  "itens": [
    { "produtoId": "11111111-1111-4111-8111-111111111111", "quantidade": 1 }
  ]
}
```

A resolução recebe `{ "produtoIds": ["<uuid>"] }` (máximo 100 IDs distintos) e devolve `id`, `codigo` e `descricao` na ordem solicitada. Produto inexistente ou com soft delete faz o lote falhar; o faturamento usa essa resposta como snapshot autoritativo ao criar ou alterar uma nota.

### Faturamento

| Método | Endpoint | Contrato principal |
|---|---|---|
| `GET` | `/health` | Liveness `200`; público |
| `GET` | `/ready` | `200 ok/degraded` se DB responde; `503` se PostgreSQL falha |
| `GET` | `/metrics` | Métricas Prometheus, inclusive retry e circuit breaker; exige `X-Gateway-Token` |
| `POST` | `/api/notas` | Cria nota `ABERTA` com itens `{ produtoId, quantidade }`; metadados vêm do estoque; número vem da sequence; `201` |
| `GET` | `/api/notas?cursor=&limit=` | Keyset por número decrescente; limite de 1 a 100 |
| `GET` | `/api/notas/{id}` | Busca nota e todos os itens |
| `PUT` | `/api/notas/{id}` | Substitui itens `{ produtoId, quantidade }` somente enquanto `ABERTA`; renova snapshots pelo estoque |
| `DELETE` | `/api/notas/{id}` | Exclui somente nota `ABERTA`; `204` |
| `POST` | `/api/notas/{id}/imprimir` | Exige `Idempotency-Key`; fluxo síncrono (HTTP + Polly), fecha a nota somente após baixa confirmada (`200`) |
| `POST` | `/api/notas/{id}/imprimir-async` *(alvo)* | Exige `Idempotency-Key`; reserva claim e grava comando no Transactional Outbox para baixa via RabbitMQ (`202 Accepted`) |
| `POST` | `/notas/{id}/imprimir` | Alias disponível diretamente no serviço; não é exposto pelo gateway |
| `GET` | `/api/internal/auth/validate` | Subrequest do gateway; `204` para JWT válido; não exige `X-Gateway-Token` |

Uma repetição concluída de impressão devolve o resultado persistido e o header `Idempotency-Replayed: true`. Reuso da mesma chave com outro payload/recurso retorna `409`.

Se o processo cair depois de o estoque confirmar, mas antes de o faturamento concluir, a nota conserva a claim `PROCESSING`. Falha ambígua de rede, timeout ou cancelamento faz o mesmo, porque o faturamento não consegue provar se houve commit remoto; o lease é liberado para replay imediato, mas editar/excluir continua bloqueado. O procedimento seguro é repetir a impressão (ou aguardar o fluxo de reconciliação assíncrona via RabbitMQ), que reclama a claim e reconcilia com a baixa idempotente do estoque. Somente uma rejeição determinística confirmada, como saldo insuficiente, muda a claim para `FAILED`.

### Frontend

| Rota | Proteção | Tela |
|---|---:|---|
| `/login` | Pública | Entrada do JWT do IdP (em `development`, botão opcional assina HS256 via Web Crypto para o segredo padrão do Compose; removido nos builds `docker`/`staging`/`production`) |
| `/produtos` | `AuthGuard` | Listagem keyset com infinite scroll, edição e soft delete com `expectedVersion` |
| `/produtos/novo` | `AuthGuard` | Cadastro com formulário reativo e validação assíncrona de código |
| `/produtos/{id}/editar` | `AuthGuard` | Edição com `expectedVersion` |
| `/notas` | `AuthGuard` | Listagem keyset, badges, visualização de itens, exclusão de nota `ABERTA` e impressão idempotente |
| `/notas/nova` | `AuthGuard` | Emissão de múltiplos itens com `FormArray` |
| `/notas/{id}/editar` | `AuthGuard` | Edição de itens de nota `ABERTA` com proteção contra alteração de notas fechadas |

## Resiliência da impressão

O fluxo faturamento → estoque aplica:

- timeout de `3 s` por tentativa;
- tentativa inicial mais 3 retries, com backoff `200 ms`, `400 ms` e `800 ms`;
- retry apenas para falha de rede, timeout, `408`, `429` ou `5xx`;
- circuit breaker aberto por `30 s` após 3 operações lógicas consecutivas com falha;
- transações locais curtas, nunca abertas durante a chamada HTTP;
- chave downstream estável `nf-impressao:{notaId}` para impedir dupla baixa;
- resposta `503` amigável quando o estoque falha, mantendo a nota `ABERTA` e uma claim ambígua segura para replay.

No pior caso de timeout, uma operação lógica pode levar aproximadamente `4 × 3 s + 1,4 s = 13,4 s`, além do overhead de rede.

### Teste manual: parar o estoque

1. Suba a stack e valide as APIs:

```bash
docker compose up --build -d
docker compose ps
curl http://localhost:8081/ready
curl http://localhost:8082/ready
```

2. Prepare dados determinísticos no ambiente local. Os comandos removem apenas os UUIDs reservados para este roteiro:

```bash
docker compose exec -T estoque-db psql -U nf_user -d estoque_db -v ON_ERROR_STOP=1 -c "DELETE FROM idempotency_keys WHERE resource_id = '22222222-2222-4222-8222-222222222222'; INSERT INTO produtos (id,codigo,descricao,saldo,version,deleted_at) VALUES ('11111111-1111-4111-8111-111111111111','RESILIENCIA-001','Produto do teste de resiliência',10,1,NULL) ON CONFLICT (id) DO UPDATE SET saldo=10, version=1, deleted_at=NULL, updated_at=CURRENT_TIMESTAMP;"

docker compose exec -T faturamento-db psql -U nf_user -d faturamento_db -v ON_ERROR_STOP=1 -c "DELETE FROM idempotency_keys WHERE resource_id = '22222222-2222-4222-8222-222222222222'; DELETE FROM itens_nota_fiscal WHERE nota_fiscal_id = '22222222-2222-4222-8222-222222222222'; DELETE FROM notas_fiscais WHERE id = '22222222-2222-4222-8222-222222222222'; INSERT INTO notas_fiscais (id,status) VALUES ('22222222-2222-4222-8222-222222222222','ABERTA'); INSERT INTO itens_nota_fiscal (nota_fiscal_id,produto_id,produto_codigo,produto_descricao,quantidade) VALUES ('22222222-2222-4222-8222-222222222222','11111111-1111-4111-8111-111111111111','RESILIENCIA-001','Produto do teste de resiliência',1);"
```

3. Gere o JWT HS256 local. O helper usa `iss=korpo-auth`, `aud=korpo-services`, expira em duas horas e assina com o mesmo `JWT_SECRET` das APIs:

```powershell
$JWT = (docker compose exec -T frontend node tools/generate-dev-jwt.mjs).Trim()
$NOTA_ID = '22222222-2222-4222-8222-222222222222'
$IDEMPOTENCY_KEY = "resiliencia-$NOTA_ID"
```

O `docker-compose.override.yml` injeta as variáveis necessárias somente no target `dev`. Fora dele, forneça essas variáveis explicitamente para o helper ou use um JWT emitido pelo IdP configurado; token fictício retorna `401` antes de exercitar a resiliência.

4. Pare exatamente o serviço de estoque:

```bash
docker stop korp-estoque-service
```

5. Execute a impressão três vezes pelo gateway. Cada operação esgota seus retries e deve retornar RFC 7807 com `503`; a quarta falha rapidamente porque o circuito está aberto:

```powershell
1..4 | ForEach-Object {
  curl.exe -i -X POST "http://localhost:8080/api/notas/$NOTA_ID/imprimir" `
    -H "Authorization: Bearer $JWT" `
    -H "Idempotency-Key: $IDEMPOTENCY_KEY" `
    -H "X-Correlation-ID: teste-resiliencia-$NOTA_ID"
}
```

6. Confira logs e invariantes:

```bash
docker compose logs faturamento-service
docker compose exec -T faturamento-db psql -U nf_user -d faturamento_db -c "SELECT id, numero, status, fechada_at FROM notas_fiscais WHERE id = '22222222-2222-4222-8222-222222222222';"
docker compose exec -T estoque-db psql -U nf_user -d estoque_db -c "SELECT id, saldo, version FROM produtos WHERE id = '11111111-1111-4111-8111-111111111111';"
```

O resultado obrigatório é nota `ABERTA`, `fechada_at IS NULL`, saldo `10`. Nos logs, procure retries e a transição `Closed → Open`, todos com o correlation ID do teste.

7. Recupere o estoque, aguarde readiness e os 30 segundos do circuito, então repita com a mesma chave:

```bash
docker start korp-estoque-service
curl http://localhost:8081/ready
```

A nota passa a `FECHADA` e o saldo é debitado uma única vez. Uma nova repetição devolve `Idempotency-Replayed: true` sem nova baixa.

## Mensageria assíncrona (RabbitMQ) *(especificação alvo)*

Além da comunicação HTTP síncrona preservada (que mantém compatibilidade com o contrato atual e os 212 testes existentes), os serviços adotam uma camada híbrida de **mensageria assíncrona sobre RabbitMQ** com `RabbitMQ.Client` nativo, garantindo desacoplamento temporal, escalabilidade horizontal, confiabilidade na entrega e reconciliação automática.

### Fluxo assíncrono e eventos de domínio

```text
POST /api/notas/{id}/imprimir-async (Idempotency-Key + X-Correlation-ID)
  │
  ▼
faturamento-service (TX curta PostgreSQL):
  reserva claim PROCESSING + grava `faturamento.baixa.solicitada` em `outbox_messages`
  ──► responde 202 Accepted { notaId, operacaoId, status: "PROCESSANDO", correlationId }
  │
  ▼ OutboxPublisherWorker (FOR UPDATE SKIP LOCKED + Publisher Confirms + W3C traceparent)
RabbitMQ — exchange `korpo.events` ──► fila `estoque.baixa.solicitada`
  │
  ▼ BaixaEstoqueSolicitadaConsumer (prefetch 10, timeout 10s, ACK manual, Inbox + Idempotência)
estoque-service (TX curta PostgreSQL):
  deduplica `inbox_messages` + executa baixa atômica (`nf-impressao:{notaId}`)
  + grava `estoque.baixa.confirmada` ou `estoque.baixa.rejeitada` em `outbox_messages`
  │
  ▼ OutboxPublisherWorker
RabbitMQ — exchange `korpo.events` ──► fila `faturamento.baixa.resultado`
  │
  ▼ ResultadoBaixaConsumer (ACK manual + Inbox)
faturamento-service (TX curta PostgreSQL):
  • se confirmada: fecha a nota (`ABERTA` → `FECHADA`), marca claim `COMPLETED` e grava `faturamento.nota.fechada` no Outbox
  • se rejeitada: marca claim `FAILED` com `errorCode`/`motivo` e mantém a nota `ABERTA`
```

Complementarmente, os serviços publicam eventos de domínio via Transactional Outbox na exchange `korpo.events`:

- **Faturamento:** `faturamento.baixa.solicitada` (também utilizado para reconciliação assíncrona de claims `PROCESSING` após falhas ambíguas) e `faturamento.nota.fechada`;
- **Estoque:** `estoque.baixa.confirmada`, `estoque.baixa.rejeitada`, `estoque.produto.criado`, `estoque.produto.atualizado` e `estoque.produto.removido`.

### Topologia de exchanges, retries e DLQ

| Tipo | Nome | Responsabilidade |
|---|---|---|
| Exchange `topic` (durable) | `korpo.events` | Roteamento de comandos e eventos de domínio entre microsserviços |
| Exchange `direct` (durable) | `korpo.retry` | Roteamento para filas de atraso com `x-message-ttl` e retorno automático via DLX |
| Exchange `direct` (durable) | `korpo.dlx` | Roteamento de mensagens esgotadas ou inválidas (*poison messages*) para DLQs |
| Fila principal | `estoque.baixa.solicitada` | Comandos de baixa consumidos pelo `estoque-service` (binding `faturamento.baixa.solicitada`) |
| Fila principal | `faturamento.baixa.resultado` | Resultados de baixa consumidos pelo `faturamento-service` (`estoque.baixa.confirmada` e `estoque.baixa.rejeitada`) |
| Filas de retry | `<fila>.retry.1s`, `<fila>.retry.5s`, `<fila>.retry.30s` | Backoff exponencial escalonado (`1 s` → `5 s` → `30 s`) para falhas transitórias |
| Dead-Letter Queues | `estoque.baixa.solicitada.dlq`, `faturamento.baixa.resultado.dlq` | Armazenamento seguro para auditoria e reprocessamento manual com headers de diagnóstico |

### Confiabilidade, resiliência, idempotência e escalabilidade

- **Confiabilidade (*at-least-once* sem perda silenciosa):** eventos são persistidos em `outbox_messages` na mesma transação local da regra de negócio (sem *dual write*). O `OutboxPublisherWorker` publica com `DeliveryMode = Persistent` e **Publisher Confirms**; consumidores só enviam **`BasicAck`** após commit no PostgreSQL.
- **Resiliência (timeouts, retry e DLQ):**
  - timeout de `5 s` na conexão/publicação AMQP e timeout de `10 s` por mensagem no consumidor;
  - falhas transitórias (banco indisponível, timeout, erro de rede) disparam até **3 retries com backoff exponencial** (`1 s`, `5 s`, `30 s`) via filas de atraso e cabeçalho `x-retry-count`;
  - falhas permanentes (JSON malformado/contrato inválido — *poison message*) ou retries esgotados seguem para a respectiva **DLQ** com `x-death-reason`, `x-original-routing-key` e `x-correlation-id`;
  - **degradação graciosa:** se o RabbitMQ ficar indisponível, o PostgreSQL continua aceitando requisições e gravando no Outbox, `/ready` reporta `200 degraded` (`rabbitmq: degraded`) sem derrubar as rotas HTTP síncronas, e o backlog é drenado automaticamente na reconexão.
- **Idempotência de ponta a ponta:** entregas duplicadas pelo broker são bloqueadas em duas camadas — deduplicação técnica por `message_id` na tabela `inbox_messages` e idempotência de negócio por `nf-impressao:{notaId}` na tabela `idempotency_keys` — impedindo dupla baixa de estoque ou duplo fechamento de nota.
- **Escalabilidade horizontal:** múltiplas réplicas de cada serviço operam como *competing consumers* com `BasicQos(prefetchCount: 10)` configurável e sem estado de negócio em memória; o worker de Outbox usa `SELECT ... FOR UPDATE SKIP LOCKED` para evitar contenção e publicação duplicada entre instâncias.

### Teste manual: indisponibilidade e fila assíncrona *(após implementação)*

1. Suba a stack com observabilidade habilitada (`docker compose --profile observability up --build -d`) e valide o RabbitMQ Management (`http://localhost:15672`) e o Jaeger (`http://localhost:16686`).
2. Pare `korp-estoque-service` e chame `POST /api/notas/{id}/imprimir-async` com `Authorization`, `Idempotency-Key` e `X-Correlation-ID`.
3. Confirme resposta imediata **`202 Accepted`**, mensagem visível na fila `estoque.baixa.solicitada` no RabbitMQ Management e nota ainda `ABERTA` no `faturamento-db`.
4. Suba novamente `korp-estoque-service`; observe o consumo automático, a baixa única no `estoque-db`, o evento de confirmação em `faturamento.baixa.resultado` e a transição da nota para `FECHADA`.
5. Pesquise o `X-Correlation-ID` ou o trace no **Jaeger** (`http://localhost:16686`) para visualizar a árvore distribuída atravessando `faturamento-service` → `RabbitMQ` → `estoque-service` → `RabbitMQ` → `faturamento-service`.

## Observabilidade

A solução implementa os três pilares de observabilidade sobre padrões abertos:

- **Logs estruturados e correlação:** JSON Console com timestamp UTC, `Service`, `CorrelationId`, `TraceId`, `MessageId`, `RoutingKey`, `Queue` e `DurationMs`. O `X-Correlation-ID` atravessa Frontend → Gateway → HTTP interno → `outbox_messages` → headers AMQP → Consumers (sem nunca registrar JWT, tokens S2S, payloads sensíveis ou connection strings).
- **Métricas (Prometheus + Grafana):**
  - APIs expõem `/metrics` (protegido por `X-Gateway-Token`) com instrumentação ASP.NET Core, HttpClient, Npgsql, resiliência HTTP (`korp.faturamento.stock.retry`, `korp.faturamento.circuit_breaker.*`) e, na evolução de mensageria *(alvo)*, o medidor `Korp.Messaging` (`korp.messaging.published`, `korp.messaging.consumed`, `korp.messaging.processing.duration`, `korp.messaging.outbox.pending`, `korp.messaging.dlq`).
  - O broker RabbitMQ expõe `rabbitmq_prometheus` em `:15692` (profundidade de filas, taxa de publish/deliver/ack, mensagens unacked e DLQ), coletado pelo Prometheus junto das APIs.
  - Grafana (`http://localhost:3000`) provisiona dashboards para saúde HTTP/circuit breaker e saúde da mensageria/Outbox/DLQ.
- **Distributed Tracing (OpenTelemetry + Jaeger):**
  - Spans instrumentados para ASP.NET Core, HttpClient, Npgsql e `ActivitySource` `Korp.Messaging` (`PRODUCER`/`CONSUMER`) com propagação W3C (`traceparent`/`tracestate`) tanto em chamadas HTTP quanto nos headers das mensagens RabbitMQ.
  - No perfil `--profile observability` *(alvo)*, o container **Jaeger** (`:4317` OTLP gRPC / `:16686` UI) recebe automaticamente os traces dos dois microsserviços; fora desse perfil, `OTEL_EXPORTER_OTLP_ENDPOINT` continua aceitando qualquer collector externo.

## Automação

- `ci.yml`: lint/format .NET e Angular, testes unitários e de integração com PostgreSQL/Redis (e RabbitMQ na etapa de mensageria), gates de cobertura de 80%, build das quatro imagens e Trivy bloqueante com SARIF;
- `security-weekly.yml`: varredura semanal do repositório e das imagens;
- `cd-staging.yml`: acionado manualmente via `workflow_dispatch`, executa o deploy ordenado dos três componentes Fly de staging e do projeto Vercel staging, compilado com o environment Angular `staging`;
- `cd-prod.yml`: promoção manual de um SHA de `main` que já possui CI verde; exige digitar `DEPLOY` e executa estoque → faturamento → gateway → Vercel; a action de setup está fixada em `setup-flyctl@1.6` e o CLI em `0.4.76` para reprodutibilidade;
- Dependabot semanal para npm, NuGet, Docker e GitHub Actions; `CODEOWNERS` define revisão por área.

Os workflows referenciam os environments GitHub `staging` e `production`. Nos dois, o smoke do gateway usa JWT efêmero para consultar `/api/produtos` e `/api/notas`, confirma a devolução do mesmo `X-Correlation-ID` e valida preflight/origem CORS antes de publicar a SPA; health/readiness e frontend também são verificados. Em produção, o CD testa tanto a URL devolvida pela action Vercel quanto o host canônico e exige uma CSP que autorize o gateway de produção. Staging cancela um deploy anterior quando uma nova execução é disparada; produção não o cancela. Ambos os workflows de CD usam disparo manual (`workflow_dispatch`) no YAML e as protection rules do environment podem exigir aprovação humana adicional.

## Cloud e produção

Nenhuma URL de produção está ativa. A checagem externa de 16/08/2026 encontrou:

| Componente | Host configurado/esperado | Estado |
|---|---|---|
| API Gateway | `https://korp-api-gateway.fly.dev` | **Não publicado:** DNS não resolve |
| Estoque | `https://korp-estoque-service.fly.dev` | **Não publicado:** DNS não resolve; a SPA não o usará diretamente |
| Faturamento | `https://korp-faturamento-service.fly.dev` | **Não publicado:** DNS não resolve; a SPA não o usará diretamente |
| Frontend/CORS | `https://korp-notas-fiscais.vercel.app` | **Não publicado:** resposta `404` |
| Gateway staging | `https://korp-api-gateway-staging.fly.dev` | Configuração e workflow preparados; deploy não comprovado |
| Frontend staging | `https://korp-notas-fiscais-staging.vercel.app` | Projeto/host estável esperado pelo workflow; deploy não comprovado |

Antes de publicar, configure o environment GitHub `production` com:

| Tipo | Nomes obrigatórios |
|---|---|
| Secrets Fly/dados | `FLY_API_TOKEN`, `ESTOQUE_DATABASE_URL` (Neon pooler), `ESTOQUE_MIGRATION_DATABASE_URL` (Neon direto), `FATURAMENTO_DATABASE_URL` (pooler), `FATURAMENTO_MIGRATION_DATABASE_URL` (direto), `REDIS_URL`, `RABBITMQ_URL` *(alvo, `amqps://...`)*, `JWT_SECRET` (≥32 caracteres), `ESTOQUE_SERVICE_TOKEN` (≥32 caracteres), `GATEWAY_SERVICE_TOKEN` (≥32 caracteres) |
| Secrets Vercel | `VERCEL_TOKEN`, `VERCEL_ORG_ID`, `VERCEL_PROJECT_ID` |
| Variables | `ESTOQUE_FLY_APP`, `FATURAMENTO_FLY_APP`, `GATEWAY_FLY_APP` |
| Variables opcionais | `ESTOQUE_READY_URL`, `FATURAMENTO_READY_URL`, `GATEWAY_HEALTH_URL`; sem elas, o workflow deriva `https://<app>.fly.dev/...` |

O CD valida presença/tamanho e faz stage dos secrets antes de cada deploy. As URLs de aplicação viram `ConnectionStrings__Postgres`; as URLs diretas permanecem `*_MIGRATION_DATABASE_URL`; Redis vira `Redis__ConnectionString`; RabbitMQ *(alvo)* vira `RabbitMq__ConnectionString`; o JWT vira `Jwt__Secret`; o token faturamento→estoque vira `ServiceAuth__BillingToken` no estoque e `Services__EstoqueServiceToken` no faturamento; e `GATEWAY_SERVICE_TOKEN` recebe o mesmo segredo exclusivo nos três apps. Em produção, placeholders contendo `change-me`, `development` ou `dev-only` são recusados. Só marque uma URL como ativa depois de validar `/health`, `/ready` e o fluxo completo via gateway.

Para promover, abra **Actions → CD - Production → Run workflow**, informe o SHA já validado em `main` e digite exatamente `DEPLOY`. O job recusa commits fora de `main` ou sem execução bem-sucedida de `ci.yml` para o mesmo SHA.

No environment `staging`, use credenciais isoladas: `STAGING_ESTOQUE_DATABASE_URL`, `STAGING_ESTOQUE_MIGRATION_DATABASE_URL`, `STAGING_FATURAMENTO_DATABASE_URL`, `STAGING_FATURAMENTO_MIGRATION_DATABASE_URL`, `STAGING_REDIS_URL`, `STAGING_RABBITMQ_URL` *(alvo)*, `STAGING_JWT_SECRET` (≥32), `STAGING_ESTOQUE_SERVICE_TOKEN` (≥32), `STAGING_GATEWAY_SERVICE_TOKEN` (≥32) e `VERCEL_STAGING_PROJECT_ID`, além dos secrets compartilhados `FLY_API_TOKEN`, `VERCEL_TOKEN` e `VERCEL_ORG_ID`. Não aponte staging para bancos, brokers ou tokens de produção.

## Documentação técnica

Decisões, LINQ/EF Core, ciclos Angular, tratamento de erros, concorrência, idempotência, mensageria assíncrona (RabbitMQ, Outbox/Inbox, retry e DLQ), observabilidade (logs, Prometheus, Grafana e Jaeger), segurança, SPOFs e trade-offs estão em [TECHNICAL_DETAILS.md](TECHNICAL_DETAILS.md).
