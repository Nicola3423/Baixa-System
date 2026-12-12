# Detalhes técnicos e atendimento aos requisitos

Este documento descreve o código que existe no monorepo, explicita as divergências deliberadas e especifica a arquitetura alvo aprovada para a evolução de mensageria assíncrona e observabilidade completa. O contexto inicial citava Go, Gin, `pgxpool`, `gobreaker`, `slog`, Goose e Go Modules; solicitações posteriores mudaram a implementação para .NET. A solução final usa ASP.NET Core 8 e equivalentes nativos da stack C#, sem afirmar bibliotecas Go inexistentes.

> Estado da evolução híbrida *(especificação alvo)*: toda a camada síncrona (HTTP + Polly, idempotência PostgreSQL, EF Core Migrations, OpenTelemetry, Prometheus e Grafana base) já está implementada e validada. As seções marcadas com *(alvo)* detalham a especificação aprovada para **RabbitMQ (`RabbitMQ.Client` nativo, Outbox/Inbox, retry TTL, timeouts, DLQ e reconciliação)** e **observabilidade expandida (Jaeger OTLP local, propagação W3C nas filas, `rabbitmq_prometheus` e dashboards de mensageria)**, pronta para a fase de implementação no código.

## Visão geral da solução

O frontend Angular 20.3 é uma SPA standalone com lazy loading por rota. Estoque e faturamento são serviços ASP.NET Core 8 independentes, cada um dividido em Domain, Application, Infrastructure e API e proprietário de seu banco PostgreSQL. Toda chamada do browser passa pelo API Gateway. Redis é uma soft dependency operacional; a indisponibilidade dele não bloqueia o negócio nem torna a API unready se o PostgreSQL estiver disponível. Na evolução híbrida *(alvo)*, o RabbitMQ complementa o HTTP síncrono com filas duráveis respaldadas por Transactional Outbox/Inbox no PostgreSQL, mantendo degradação segura quando o broker está temporariamente fora do ar.

O fluxo crítico síncrono de impressão (preservado) é:

```text
POST gateway /api/notas/{id}/imprimir
        │ JWT + Idempotency-Key + X-Correlation-ID
        ▼
auth_request no faturamento
        ▼
TX curta: remove chave expirada, reclama lease e valida NF ABERTA/itens
        │ commit antes de qualquer I/O remoto
        ▼
Circuit breaker → retry 200/400/800 ms → timeout 3 s por tentativa
        │ JWT + X-Service-Token + correlation ID + chave downstream estável
        ▼
POST estoque /api/internal/estoque/baixas
        ▼
TX estoque: idempotência + FOR UPDATE ordenado + baixa atômica
        ▼
TX curta faturamento: ABERTA → FECHADA + resposta idempotente (+ evento Outbox)
```

O fluxo assíncrono via RabbitMQ *(alvo)* complementa o desenho acima sem quebrar contratos síncronos:

```text
POST gateway /api/notas/{id}/imprimir-async
        │ JWT + Idempotency-Key + X-Correlation-ID + traceparent
        ▼
TX curta faturamento: reserva claim PROCESSING + valida NF ABERTA/itens
        │ + grava `faturamento.baixa.solicitada` em `outbox_messages`
        ▼ responde imediatamente 202 Accepted
OutboxPublisherWorker (FOR UPDATE SKIP LOCKED + Publisher Confirms)
        │ exchange `korpo.events` → fila `estoque.baixa.solicitada`
        ▼
BaixaEstoqueSolicitadaConsumer (prefetch 10, timeout 10s, ACK manual)
        │ TX estoque: Inbox (`message_id`) + baixa atômica (`nf-impressao:{notaId}`)
        │ + grava `estoque.baixa.confirmada` ou `estoque.baixa.rejeitada` em `outbox_messages`
        ▼
OutboxPublisherWorker (estoque) → exchange `korpo.events` → fila `faturamento.baixa.resultado`
        ▼
ResultadoBaixaConsumer (ACK manual + Inbox)
        │ TX curta faturamento:
        │   confirmada → ABERTA → FECHADA + claim COMPLETED + Outbox `faturamento.nota.fechada`
        │   rejeitada  → mantém ABERTA + claim FAILED (com errorCode/motivo)
```

## Decisões de stack e organização

### ASP.NET Core Controllers e Clean Architecture

Controllers foram escolhidos em vez de Minimal APIs porque o domínio possui vários contratos, respostas RFC 7807, autenticação por policy, validação por `[ApiController]` e testes de contrato HTTP. A separação em classes deixa rota, binding e metadados `ProducesResponseType` próximos, sem colocar regra de negócio no handler. Minimal APIs reduziriam boilerplate, mas exigiriam grupos/filtros próprios para recuperar a mesma organização.

| Diretório | Responsabilidade |
|---|---|
| `src/*Api` | Controllers, middleware, auth, health, DI e composição da aplicação |
| `src/*Domain` | Entidades, value objects, erros e interfaces sem ASP.NET/EF |
| `src/*Application` | Use cases e DTOs; regras puras e orquestração |
| `src/*Infrastructure` | Npgsql, EF Core, Redis e cliente HTTP resiliente |
| `migrations` | EF Core Migrations e executável de aplicação/rollback separado da API |
| `tests` | Testes de domínio, aplicação, contrato, infraestrutura e integração PostgreSQL |

As APIs não guardam sessão nem estado de negócio em memória. O circuit breaker é deliberadamente por processo; idempotência e dados persistem no PostgreSQL, permitindo múltiplas réplicas sem sticky session.

### Correspondência da stack antiga

| Termo da versão Go do enunciado | Implementação efetiva .NET 8 |
|---|---|
| Gin | ASP.NET Core Controllers e middleware pipeline |
| `pgxpool` | Npgsql 8.0.9 com `NpgsqlDataSource` singleton |
| GORM | EF Core 8 com provider Npgsql nos dois microsserviços |
| `gobreaker` + `cenkalti/backoff` | Polly 8.7.0 |
| `slog` | `Microsoft.Extensions.Logging` com JSON Console e scopes |
| Goose | EF Core Migrations 8 com provider Npgsql |
| Go Modules | NuGet por `.csproj`/`PackageReference` e soluções `.sln` |

Não há `go.mod`, binário Go, Gin ou `pgxpool`. Manter artefatos nominais de duas stacks aumentaria superfície de manutenção sem valor para o desafio.

### Persistência: EF Core no runtime e nas migrations

- EF Core é usado no CRUD/listagem de produtos e notas, na resolução set-based de produtos e na baixa transacional/idempotente do estoque. Leituras usam LINQ e `AsNoTracking`; mutações simples usam `ExecuteUpdateAsync`.
- Locks pessimistas e comandos PostgreSQL específicos do lote de estoque são executados pela API relacional do próprio EF Core (`FromSqlInterpolated`/`ExecuteSqlInterpolatedAsync`) dentro de uma única transação curta. Não existe repositório Npgsql manual no domínio de estoque.
- Npgsql direto permanece encapsulado no fluxo de impressão do faturamento, no bootstrap das migrations e nos probes de baixo nível, onde advisory locks e operações operacionais específicas precisam ser explícitos. O `NpgsqlDataSource` continua sendo o driver/pool compartilhado pelo EF Core.
- EF Core Migrations é o único mecanismo de versionamento do schema. Os executáveis dedicados chamam `Database.MigrateAsync` no `up` e `IMigrator.MigrateAsync` no rollback, mantendo migrations fora do startup concorrente das réplicas.
- O DDL PostgreSQL crítico permanece explícito dentro das classes `Migration`. Comandos contendo `CONCURRENTLY` usam `migrationBuilder.Sql(..., suppressTransaction: true)`, preservando índices concorrentes, filtros parciais, `INCLUDE`, sequence, timeouts de role e reparo após falha.
- Cada serviço possui `DbContext`, model snapshot e tabela de histórico EF isolada. O bootstrap mantém advisory lock, cria o índice único do histórico com `CONCURRENTLY` e converte automaticamente um histórico legado apenas quando ele forma um prefixo contíguo reconhecido.

Não existem dois donos concorrentes do schema: os antigos metadados de migração são aceitos somente durante a adoção controlada e removidos depois que os IDs correspondentes são registrados na history do EF Core.

### Por que PostgreSQL

PostgreSQL oferece as primitivas centrais deste desenho: sequence, índices parciais e covering com `INCLUDE`, DDL `CONCURRENTLY`, `FOR UPDATE`, JSONB, constraints e transações fortes. Neon fornece compatibilidade PostgreSQL e endpoint pooler serverless. O custo é usar recursos específicos do fornecedor e aceitar cold start/limites de conexão do plano escolhido; abstrair para o menor denominador comum prejudicaria concorrência e desempenho.

## Frontend Angular

### Versão e atualização de segurança

O scaffold original usava Angular 17. A árvore apresentava 10 achados `HIGH` no `npm audit` sem remediação segura dentro daquela major; como o requisito formal aceita Angular 17 ou superior, a solução migrou incrementalmente e terminou com versões exatas no lockfile:

| Pacote/runtime | Versão final |
|---|---:|
| Angular core/common/forms/router/compiler/animations | `20.3.36` |
| Angular CLI / build-angular | `20.3.43` |
| Angular Material / CDK | `20.2.14` |
| Angular ESLint | `20.7.0` |
| ESLint, flat config | `9.39.5` |
| TypeScript | `5.9.3` |
| Zone.js / RxJS | `0.15.1` / `7.8.x` |
| Node | `>=20.19.0`; imagem `node:20.19-alpine` |

Overrides transitivos de `less`, `uuid` e `webpack-dev-server` estão declarados, reproduzíveis pelo `package-lock.json`. Tanto o audit completo quanto `--omit=dev` terminam com zero vulnerabilidades. A migração preservou os componentes standalone; Angular 19+ apenas tornou standalone o padrão e permitiu remover metadata redundante, sem alterar a arquitetura.

### Arquitetura, lazy loading e estado

Todas as páginas são standalone e carregadas com `loadComponent`. `core/` concentra auth, guard, interceptors, loading e modelo global de erro; `features/produtos` e `features/notas` isolam cada contexto; `shared/` contém shell e loading visual.

Foi adotada uma combinação intencional:

- signals para estado local síncrono de UI (`loading`, listas, erro, item imprimindo) e change detection `OnPush`;
- RxJS para HTTP, cancelamento, retry, paginação e composição assíncrona;
- services por feature, sem store global NgRx, porque não há estado compartilhado complexo nem comandos offline.

Essa escolha reduz boilerplate e mantém cancelamento/backpressure explícitos. Se surgirem edição colaborativa, cache normalizado entre muitas telas ou histórico de ações, NgRx passa a ter melhor relação custo/benefício.

### Ambientes

| Configuração Angular | Arquivo | Gateway usado pelo browser |
|---|---|---|
| development | `environment.ts` | `http://localhost:8080` |
| docker | `environment.docker.ts` | `http://localhost:8080` |
| staging | `environment.staging.ts` | `https://korp-api-gateway-staging.fly.dev` |
| production | `environment.production.ts` | `https://korp-api-gateway.fly.dev` |

Um `docker build` direto usa `ANGULAR_CONFIGURATION=production` por padrão. O Compose sobrescreve o build arg para `docker`, pois o JavaScript roda no browser do host e deve alcançar `localhost:8080`. No Vercel, `tools/vercel-build.mjs` prioriza `ANGULAR_CONFIGURATION=staging|production` explícito; sem override, usa `production` apenas para `VERCEL_ENV=production` e `staging` nos demais ambientes, rejeitando valor desconhecido. Os três builds foram exercitados; os hosts cloud continuam sendo configuração, não prova de deploy ativo.

### Ciclos de vida Angular

`ngOnInit` monta fluxos que dependem de rota/serviços e dispara o primeiro fetch. `ngAfterViewInit` só é usado onde há dependência real da view materializada. `ngOnDestroy` encerra produtores locais, observers de DOM e formulários; `takeUntilDestroyed` cancela subscriptions e requisições ligadas à instância.

| Componente | `OnInit` | `AfterViewInit` | `OnDestroy` | Motivação |
|---|---:|---:|---:|---|
| `AppComponent` | Não | Não | Não | Host declarativo do router/loading |
| `AppShellComponent` | Não | Não | Não | Toolbar e navegação sem recurso próprio |
| `LoginComponent` | Não | Não | Não | Submit síncrono; não mantém subscription |
| `GlobalLoadingComponent` | Não | Não | Não | Consome signal do serviço no template |
| `ProdutoListComponent` | Sim | Não | Sim | Conecta `loadMore$`, busca primeira página; completa Subject no destroy |
| `ProdutoFormComponent` | Sim | Não | Sim | Lê rota, instala validador assíncrono e busca edição; desabilita formulário ao sair |
| `NotaListComponent` | Sim | **Sim** | Sim | Monta keyset no init; registra `IntersectionObserver` depois de viewport/sentinel existirem; desconecta observer/frame no destroy |
| `NotaFormComponent` | Sim | Não | Sim | Cria primeiro item do `FormArray` e percorre catálogo; cancela carga/emissão |
| `StatusBadgeComponent` | Não | Não | Não | Componente puramente derivado de input |

No `NotaListComponent`, criar o `IntersectionObserver` no construtor ou em `OnInit` arriscaria acessar `ViewChild` antes da view. O hook `AfterViewInit` é, portanto, funcional e não apenas documental.

### Operadores RxJS

| Operador/recurso | Onde | Motivação técnica |
|---|---|---|
| `Observable` | services, validator e componentes | Contrato cancelável/componível para HTTP e eventos |
| `switchMap` | rota do formulário de produto; validador de código | Cancela busca/validação anterior quando chega valor mais novo |
| `exhaustMap` | infinite scroll de produtos e notas | Ignora novo gatilho enquanto a página atual está em voo; evita cursor duplicado |
| `takeUntilDestroyed` | páginas de produto e nota | Vincula subscription à instância e impede atualização depois da navegação |
| `catchError` | interceptador, páginas e validator | Converte falha em feedback, `EMPTY`, erro de validação ou repropagação |
| `finalize` | loading global, submit, impressão e listagem | Limpa flags em sucesso, falha ou cancelamento |
| `retry({ count: 3, delay })` | leituras e impressão | Repete somente falhas transitórias com backoff exponencial |
| `expand` | catálogo e validação de código único | Segue `nextCursor` até `hasMore=false` sem recursão imperativa |
| `reduce` | catálogo/código único | Agrega páginas em uma lista ou boolean final |
| `defer` | interceptor de loading | Incrementa contador no momento da subscription, inclusive em retry |
| `timer` | debounce do validator e backoff | Atraso cancelável integrado ao scheduler RxJS |
| `map` | rota, página e validação | Transformações puras sem efeito colateral |
| `of` / `EMPTY` | criação e recuperação local | Representam valor síncrono/encerramento no mesmo pipeline |
| `throwError` | interceptor e política de retry | Preserva o erro original para o chamador |

O retry do browser é UX, não a garantia distribuída. `POST /api/notas` não é repetido automaticamente. A impressão pode ser repetida porque o UUID é criado uma vez por clique, permanece no `HttpRequest` durante as subscriptions de retry e é reconhecido pelo backend.

### Interceptores, guard e formulários

- `authLoadingInterceptor` adiciona `Authorization`, gera UUID em `X-Correlation-ID` e mantém um contador global, evitando apagar loading enquanto há requisições paralelas.
- `errorInterceptor` apresenta um único SnackBar amigável para `503`, invalida sessão em `401` e repropaga o erro.
- `AuthGuard` preserva `returnUrl` e impede lazy routes sem token utilizável.
- Produtos usam Reactive Forms, saldo mínimo zero e validador assíncrono de código único.
- Notas usam `FormArray`, impedem produto duplicado e quantidade menor que um.
- A tela desabilita imprimir se o status não é `ABERTA`, mostra `MatProgressSpinner` e gera `crypto.randomUUID()` como `Idempotency-Key`.

### Angular Material

Angular Material foi escolhido por acessibilidade, consistência, integração com Reactive Forms e componentes prontos para toolbar, card, input, select, botão, snackbar, progress bar e spinner. Imports granulares, lazy routes, `OnPush` e budgets de bundle mitigam o custo de tamanho e tema. O badge de status é CSS semântico próprio porque possui apenas dois estados e não precisa do comportamento de um chip interativo.

## Backend .NET e LINQ

### Bibliotecas principais

| Biblioteca | Uso |
|---|---|
| ASP.NET Core 8 | Controllers, auth, DI, middleware, health e Problem Details |
| EF Core + Npgsql provider | CRUD/listagem dos dois serviços, baixa de estoque e queries LINQ |
| Npgsql 8.0.9 | provider, pool compartilhado, probes e SQL operacional especializado |
| Polly 8.7.0 | timeout, retry e circuit breaker do estoque (e políticas de resiliência de publicação) |
| RabbitMQ.Client *(alvo)* | cliente AMQP nativo assíncrono para Outbox publisher, consumers, Publisher Confirms, ACK manual, retry TTL e DLQ |
| StackExchange.Redis | conexão lazy e probe Redis |
| EF Core Migrations 8 + Npgsql | migrations versionadas, model snapshot e DDL PostgreSQL explícito |
| OpenTelemetry | instrumentação ASP.NET, HttpClient, Npgsql e `ActivitySource` de mensageria; Prometheus e OTLP (Jaeger) |

Dependências backend são pinadas em `PackageReference` dentro dos `.csproj`; as soluções `.sln` agregam build/test. O frontend usa `package-lock.json` e CI com `npm ci`. Dependabot verifica NuGet, npm, Docker e GitHub Actions semanalmente.

### Três usos distintos de LINQ

Os exemplos abaixo são executados por `EfNotaRepository` e `EfProdutoRepository` e traduzidos pelo provider Npgsql.

1. Lookup read-only por chave, sem custo de tracking:

```csharp
var linha = await db.NotasFiscais
    .AsNoTracking()
    .SingleOrDefaultAsync(nota => nota.Id == id, cancellationToken);
```

`SingleOrDefaultAsync` expressa a cardinalidade esperada e `AsNoTracking` reduz memória em leitura.

2. Paginação keyset pelo número imutável e único:

```csharp
var consulta = db.NotasFiscais.AsNoTracking();
if (antesDoNumero.HasValue)
    consulta = consulta.Where(nota => nota.Numero < antesDoNumero.Value);

var linhas = await consulta
    .OrderByDescending(nota => nota.Numero)
    .Take(quantidade)
    .ToArrayAsync(cancellationToken);
```

O predicado usa o índice de `numero` e evita o descarte crescente de linhas de `OFFSET`.

3. Carregamento set-based de itens da página, sem N+1:

```csharp
var linhasItens = await db.ItensNotaFiscal
    .AsNoTracking()
    .Where(item => idsNotas.Contains(item.NotaFiscalId))
    .OrderBy(item => item.NotaFiscalId)
    .ThenBy(item => item.Id)
    .ToArrayAsync(cancellationToken);

var porNota = linhasItens.ToLookup(item => item.NotaFiscalId);
```

A listagem sempre faz duas queries independentemente de N: uma para a página de notas e outra `WHERE ... IN (...)` para todos os itens. Isso elimina N+1 e evita a multiplicação/cartesian explosion de um `Include` com coleção.

Outros usos relevantes incluem `AnyAsync` para detectar claim de impressão ativo e `ExecuteDeleteAsync` para substituir itens em uma única operação SQL.

### Snapshot autoritativo de produto

O contrato público de criação/alteração de nota aceita somente `produtoId` e `quantidade`, com no máximo 100 produtos distintos. Antes de abrir a curta transação local, o faturamento chama `POST /api/internal/produtos/resolver` uma única vez, propagando JWT, `X-Correlation-ID` e a credencial faturamento→estoque. O estoque resolve todos os UUIDs ativos em uma única query LINQ/EF Core traduzida para `ANY`, com timeout de cinco segundos, e restaura a ordem pedida na projeção em memória. Código e descrição persistidos no item vêm exclusivamente dessa resposta; valores inventados pelo navegador não fazem parte do request.

Produto ausente ou soft deleted invalida o lote inteiro com `404`. A consulta HTTP está protegida pelo mesmo pipeline de timeout/retry/circuit breaker e acontece fora da transação do faturamento, evitando lock de banco durante I/O remoto. O snapshot conserva a descrição fiscal no tempo, mesmo que o cadastro do produto mude depois.

### Pool e timeouts

Cada processo possui um `DatabaseManager` singleton, dono de um único `NpgsqlDataSource`. O `DbContext` scoped recebe esse mesmo data source, portanto o EF Core não cria um segundo pool; conexões são emprestadas somente durante cada operação e devolvidas ao pool ao final.

| Configuração | Valor/razão |
|---|---|
| `MinPoolSize` | `0`, compatível com scale-to-zero/cold start |
| `MaxPoolSize` | `5`, preserva o orçamento de conexões Neon definido no desafio |
| connect/command timeout | `5 s` |
| connection idle lifetime | `60 s` |
| connection lifetime | `300 s` |
| auto-prepare | desativado, reduz estado por conexão em pooler serverless |

O teto é por processo: `5 × serviços × réplicas`. Duas APIs com uma réplica podem reservar até dez conexões se compartilharem o mesmo compute; dimensionamento deve considerar o limite Neon.

## Tratamento de erros RFC 7807

Erros esperados são `Resultado`/`Resultado<T>` com `TipoErro`; Domain/Application não conhecem HTTP e exceptions não são usadas como fluxo normal. O controller transforma o valor na borda:

```csharp
var resultado = await casosUso.ObterPorIdAsync(id, cancellationToken);
return resultado.EhSucesso
    ? Ok(resultado.Valor)
    : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
```

O adaptador cria Problem Details uniforme:

```csharp
var problema = new ProblemDetails {
    Type = $"urn:problem:faturamento:{codigoErro.Replace('.', ':')}",
    Title = titulo,
    Status = status,
    Detail = detalhe,
    Instance = httpContext.Request.Path
};
problema.Extensions["errorCode"] = codigoErro;
problema.Extensions["correlationId"] = httpContext.TraceIdentifier;
```

| Categoria | HTTP | Exemplo |
|---|---:|---|
| validação/binding | `400` | cursor, item, saldo ou chave inválida |
| autenticação | `401` | JWT ausente/inválido, com `WWW-Authenticate: Bearer` |
| autorização | `403` | token de gateway ausente em rota pública ou token de serviço ausente no endpoint interno |
| não encontrado | `404` | produto apagado ou nota inexistente |
| conflito | `409` | versão divergente, nota fechada ou idempotência conflitante |
| regra de saldo | `422` | saldo insuficiente |
| dependência/timeout | `503` | PostgreSQL ou estoque indisponível; `Retry-After: 5` |
| inesperado | `500` | exception capturada por `GlobalExceptionHandler` |

O corpo usa `type`, `title`, `status`, `detail`, `instance`, `errorCode` e `correlationId`; stack trace e connection string não são expostos. O handler global trata falhas inesperadas, enquanto cancelamento do cliente não tenta escrever resposta depois da desconexão. Repositórios aplicam deadline de 5 segundos por operação.

## Segurança

### Borda e identidade

- O nginx usa `auth_request` para validar o JWT no serviço dono da rota; produtos e notas têm endpoints de validação separados.
- Depois da validação, o nginx substitui qualquer header vindo do cliente e injeta `X-Gateway-Token`. Controllers de produtos/notas exigem ao mesmo tempo JWT e a policy `GatewayAuth`; uma chamada direta ao host do backend com somente JWT recebe `403`, preservando CORS e rate limit da borda.
- As APIs validam assinatura HS256, algoritmo, issuer, audience, expiração e lifetime; não aceitam token sem `exp`.
- O gateway aplica 100 requisições/minuto por IP, burst 20 e no máximo 50 conexões concorrentes por chave.
- CORS usa uma origem configurada, nunca `*`; preflight é tratado sem auth.
- O gateway normaliza `X-Correlation-ID`, remove headers CORS conflitantes dos upstreams e devolve 401/403/429 em RFC 7807.
- Frontend nginx/Vercel e gateway enviam CSP, `X-Content-Type-Options`, `X-Frame-Options`, Referrer/Permissions Policy; Vercel também configura HSTS.
- Fly/Vercel terminam TLS publicamente. No Fly, tráfego serviço-a-serviço usa a rede privada `.internal`.

O `GATEWAY_SERVICE_TOKEN` tem ao menos 32 bytes, é comparado em tempo constante e, em Production, rejeita placeholders contendo `change-me`, `development` ou `dev-only`. O mesmo segredo é provisionado no gateway e nas duas APIs; o cliente não o recebe. `/metrics` exige essa policy sem exigir JWT, permitindo scrape pelo Prometheus, que lê o token de um config-file do Compose. `/health`, `/ready` e `/api/internal/auth/validate` não exigem o token gateway; nos subrequests de autenticação o nginx limpa explicitamente o header.

Os endpoints internos de baixa e resolução de produtos exigem outra credencial: JWT autenticado e `X-Service-Token` com ao menos 32 bytes, também comparado em tempo constante. Esse token faturamento→estoque é injetado por environment/secret e nunca é logado. O gateway não roteia essas operações internas para clientes.

### Validação e secrets

Reactive Forms antecipam erro de UX; Data Annotations validam binding; entidades/value objects repetem invariantes na fronteira do domínio; constraints do PostgreSQL são a última linha de defesa. Connection strings, JWT, CORS, Redis, token gateway→APIs e token faturamento→estoque vêm de environment variables. O startup falha rapidamente se uma configuração de segurança obrigatória for fraca ou ausente.

O produto não emite JWT nem implementa refresh/revogação: assume IdP externo. Para onboarding local e smoke automatizado, `tools/generate-dev-jwt.mjs` cria um HS256 de duas horas e se recusa a rodar com `NODE_ENV=production`; o override fornece as configurações apenas ao target `dev`, o CD as injeta apenas no runner e o runtime nginx publicado nem inclui Node. O token informado pelo usuário fica em `sessionStorage`, uma opção simples para o desafio, ainda sujeita a XSS; CSP reduz, mas não elimina, esse risco.

## Resiliência e transações

A ordem externa → interna da policy Polly é:

```text
Circuit Breaker → Retry → Timeout por tentativa → HttpClient
```

- tentativa inicial + 3 retries em `200/400/800 ms`;
- timeout otimista de `3 s` por tentativa;
- transitórios: rede, timeout, `408`, `429` e `5xx`;
- `4xx` de negócio não são repetidos nem alimentam o breaker;
- breaker abre após 3 operações lógicas consecutivas esgotadas e fica aberto por `30 s`;
- cancelamento do cliente não é convertido em retry;
- cada tentativa cria novo `HttpRequestMessage` e propaga JWT, service token, correlação e idempotência.

O breaker envolve o retry, portanto uma operação esgota quatro tentativas e conta como uma falha do breaker. O pior caso aproximado é `13,4 s`. Logs e métricas registram retries/transições; segredos não entram em tags.

O faturamento usa duas transações locais curtas: claim/leitura antes do HTTP e fechamento/resposta depois dele. Nunca mantém conexão ou lock durante rede. Rejeição determinística confirmada pelo estoque, como validação ou saldo insuficiente, muda a claim para `FAILED`. Falha ambígua — rede, timeout, cancelamento ou resposta perdida — mantém `PROCESSING`, mas coloca `locked_until` no instante atual para permitir replay imediato. A nota continua `ABERTA`; em indisponibilidade, a API retorna `503` amigável. Se o estoque já confirmou ou o commit posterior do faturamento falhou, a repetição encontra a baixa idempotente e conclui a nota.

## Concorrência e consistência

### Optimistic lock de produtos

`produtos.version` é `BIGINT NOT NULL DEFAULT 1`. Atualização de saldo usa uma única instrução condicional:

```sql
UPDATE produtos
   SET saldo = saldo - @quantidade,
       version = version + 1,
       updated_at = clock_timestamp()
 WHERE id = @id
   AND version = @expected_version
   AND saldo >= @quantidade
   AND deleted_at IS NULL;
```

Uma linha alterada significa sucesso. Zero linhas é diagnosticado como `404` (ausente/soft deleted), `409` (versão divergente) ou `422` (saldo insuficiente). Update e soft delete também exigem a versão e incrementam o campo. Isso evita lost update sem segurar lock durante a edição no browser.

### Baixa em lote e notas

Uma nota pode afetar vários produtos; patches independentes permitiriam baixa parcial. O endpoint interno agrega itens, abre uma transação, seleciona produtos ativos em ordem de UUID com `FOR UPDATE`, valida todos os saldos e executa update set-based. Qualquer falha faz rollback integral; a ordem global reduz deadlocks.

No faturamento, substituir itens/excluir uma nota usa `FOR UPDATE`, permite somente `ABERTA` e rejeita enquanto houver qualquer claim `PROCESSING`, inclusive se o lease já venceu. Isso é deliberado: o estoque pode ter commitado antes de um crash do faturamento; liberar edição pelo relógio permitiria alterar a saga ainda inconclusa. A estratégia é híbrida: optimistic lock no CRUD público de produtos, lock pessimista curto nas mutações multiagregado.

### Soft delete

Produtos nunca recebem `DELETE` físico pela API: `deleted_at` é preenchido e todas as leituras normais filtram `IS NULL`. O índice único parcial permite que um código de produto apagado seja reutilizado. Notas não têm requisito de soft delete; somente notas abertas podem ser removidas. O repositório apaga os itens explicitamente antes da nota, enquanto a FK `RESTRICT` impede que um erro de implementação produza órfãos.

## Idempotência persistida

`POST /api/notas/{id}/imprimir` exige exatamente uma chave de 1 a 255 caracteres. A tabela armazena `scope`, chave, hash SHA-256 do request canônico, `PROCESSING/COMPLETED/FAILED`, `resource_id`, resposta serializada, lease e `expires_at`.

### Faturamento

1. remove a mesma chave se `expires_at <= now`;
2. reclama lease de 30 segundos e valida hash/recurso;
3. lê nota/itens e exige `ABERTA` em transação curta;
4. chama estoque fora da transação;
5. fecha a nota e salva a resposta em nova transação curta.

Chave concluída retorna o resultado salvo e `Idempotency-Replayed: true`; mesma chave com outro request retorna `409`; claim `PROCESSING` com lease ativo retorna conflito. Na repetição da impressão, `TentarReservarAsync` reclama lease vencido ou explicitamente liberado e a chave downstream determinística consulta o resultado no estoque, reconciliando a nota sem novo débito. Update/delete não fazem essa transição, pois não conseguem provar se houve commit remoto. Apenas falha de negócio inequivocamente confirmada vira `FAILED`; falha de transporte continua `PROCESSING`.

### Estoque e janela distribuída

O faturamento deriva `nf-impressao:{notaId}` e usa a nota como `operacaoId`. O estoque persiste a claim na mesma transação da baixa e possui unicidade parcial por `(scope, resource_id)` para operação ativa/concluída. Se a resposta se perde após o commit, o retry recebe o receipt salvo sem novo débito.

Essa estratégia fecha a janela entre commit do estoque e commit posterior do faturamento sem 2PC. Resultados têm retenção lógica de 24 horas; uma chave expirada é removida ao ser reutilizada. O índice de `expires_at` prepara limpeza em lote, mas o repositório ainda não agenda um job global: chaves antigas nunca reutilizadas permanecem até uma rotina operacional de retenção.

## Mensageria assíncrona (RabbitMQ), Outbox e Inbox *(especificação alvo)*

### Modelo híbrido e escolha de `RabbitMQ.Client` nativo

A mensageria assíncrona é adicionada em modo **híbrido**, mantendo os endpoints HTTP síncronos (`POST /api/notas/{id}/imprimir` e `POST /api/internal/produtos/resolver`) intactos enquanto habilita comunicação desacoplada por fila (`POST /api/notas/{id}/imprimir-async`, reconciliação de sagas interrompidas e eventos de domínio).

Optou-se por **`RabbitMQ.Client` nativo** com componentes explícitos de Outbox, Inbox, retry TTL, DLQ e `ActivitySource` (em vez de um framework opinativo como MassTransit) pelo mesmo princípio arquitetural já aplicado ao resto do repositório: topologia 100% explícita, controle direto de transações PostgreSQL (`FOR UPDATE SKIP LOCKED`), visibilidade total de métricas/headers/timeouts, menor superfície de dependências e ausência de abstrações opacas.

### Topologia AMQP e contrato de mensagens

- **Exchanges duráveis:**
  - `korpo.events` (`topic`): publica comandos e eventos (`faturamento.baixa.solicitada`, `faturamento.nota.fechada`, `estoque.baixa.confirmada`, `estoque.baixa.rejeitada`, `estoque.produto.criado`, `estoque.produto.atualizado`, `estoque.produto.removido`).
  - `korpo.retry` (`direct`): encaminha entregas transitórias para filas de delay com `x-message-ttl` e `x-dead-letter-exchange` apontando de volta para a fila de origem.
  - `korpo.dlx` (`direct`): recebe mensagens após esgotamento de retries ou erro de contrato/desserialização (*poison messages*).
- **Filas duráveis e bindings:**
  - `estoque.baixa.solicitada` (`faturamento.baixa.solicitada`) → retries `.retry.1s` (`1000 ms`), `.retry.5s` (`5000 ms`), `.retry.30s` (`30000 ms`) → DLQ `estoque.baixa.solicitada.dlq`.
  - `faturamento.baixa.resultado` (`estoque.baixa.confirmada`, `estoque.baixa.rejeitada`) → retries `.retry.1s`, `.retry.5s`, `.retry.30s` → DLQ `faturamento.baixa.resultado.dlq`.
- **Propriedades e headers AMQP obrigatórios:** `MessageId` (UUID do registro Outbox), `ContentType = application/json`, `DeliveryMode = Persistent`, `Timestamp`, `CorrelationId`, `Type` (`event_type`), além dos headers `X-Correlation-ID`, `traceparent`, `tracestate`, `x-retry-count` e (quando enviado para DLQ) `x-death-reason` e `x-original-routing-key`.

### Transactional Outbox e Idempotent Consumer (Inbox)

Novas EF Core Migrations adicionam duas tabelas em **ambos** os bancos (`estoque_db` e `faturamento_db`), com índices criados via `CREATE INDEX CONCURRENTLY` (`suppressTransaction: true`):

- **`outbox_messages`**: `id (UUID PK)`, `event_type`, `routing_key`, `aggregate_id`, `payload (JSONB)`, `correlation_id`, `traceparent`, `tracestate`, `status (PENDING | PUBLISHED | FAILED)`, `attempts`, `next_attempt_at`, `created_at`, `published_at`, `last_error`.
  - Índice parcial em `(next_attempt_at, created_at) WHERE status = 'PENDING'` garante leitura eficiente sem varredura da tabela histórica.
  - O `OutboxPublisherWorker` consulta lotes com `SELECT ... FOR UPDATE SKIP LOCKED`, permitindo múltiplas réplicas concorrentes sem duplicação de envio, publica com **Publisher Confirms** e timeout de `5 s`, e aplica backoff exponencial em `next_attempt_at` se o broker estiver inacessível.
- **`inbox_messages`**: `message_id (UUID PK)`, `consumer`, `event_type`, `correlation_id`, `received_at`, `processed_at`.
  - Inserida na mesma transação local da regra de negócio do consumidor (`INSERT ... ON CONFLICT (message_id) DO NOTHING`). Se o `message_id` já existir, a entrega duplicada é contabilizada como `duplicate` na métrica de consumo e confirmada com `BasicAck` sem reexecutar efeitos colaterais.
  - No `estoque-service`, a chave de negócio `nf-impressao:{notaId}` na tabela `idempotency_keys` permanece como segunda barreira de idempotência, unificando a proteção entre os caminhos síncrono HTTP e assíncrono RabbitMQ.

### Timeouts, retry escalonado, DLQ, escalabilidade e reconciliação

- **Timeouts:** `5 s` na conexão/publicação AMQP; `10 s` por mensagem nos consumers (via `CancellationTokenSource` vinculado ao shutdown gracioso da aplicação); e o mesmo limite de `5 s` por operação no PostgreSQL.
- **Classificação de falhas no consumer:**
  - *Falha de negócio determinística* (ex.: saldo insuficiente `422`, produto inexistente/apagado `404`, validação `400`): **não** sofre retry nem vai para DLQ; gera evento `estoque.baixa.rejeitada` no Outbox do estoque na mesma transação e confirma `BasicAck`.
  - *Falha transitória* (PostgreSQL indisponível, deadlock, timeout): incrementa `x-retry-count` e republica na próxima fila de delay (`1 s` → `5 s` → `30 s`), confirmando a mensagem original apenas após Publisher Confirm na fila de retry.
  - *Poison message* (JSON inválido, schema incompatível) ou *retries esgotados* (`x-retry-count >= RABBITMQ_MAX_RETRIES`): encaminha imediatamente para `korpo.dlx` → `*.dlq` com metadados de diagnóstico e incrementa `korp.messaging.dlq`.
- **Escalabilidade:** cada consumidor opera em modo *competing consumers* com `BasicQos(prefetchCount: 10)` configurável via `RABBITMQ_PREFETCH_COUNT`, limitando uso de memória/pool de conexões PostgreSQL (`MaxPoolSize=5`) sob rajadas.
- **Reconciliação automática:** falhas ambíguas na impressão síncrona que mantêm claim `PROCESSING` com lease liberado passam a poder ser reconciliadas pelo fluxo assíncrono via Outbox (`faturamento.baixa.solicitada`), endereçando a janela descrita anteriormente sem exigir intervenção manual.
- **Degradação graciosa:** se o RabbitMQ cair, o Outbox continua gravando no PostgreSQL sem perda de eventos e `/ready` sinaliza `200 degraded` (`rabbitmq: degraded`), preservando a disponibilidade das rotas HTTP enquanto o broker se recupera.

## Banco, migrations e performance

### Schema e índices

- `notas_fiscais_numero_seq` gera o número no banco. Sequence garante unicidade/ordem concorrente, não ausência de lacunas; rollback pode consumir valores.
- `notas_fiscais(numero)` possui índice único.
- `notas_fiscais(status) WHERE status='ABERTA'` é parcial e pequeno.
- `itens_nota_fiscal(nota_fiscal_id)` evita scan ao carregar itens.
- o índice único covering de produtos usa a chave `codigo`, filtra `deleted_at IS NULL` e inclui `id`, `descricao`, `saldo`, `version`, `created_at`, `updated_at`.
- índices de idempotência cobrem PK, expiração, lease e unicidade por operação.

Todos os índices de negócio são criados por `CREATE [UNIQUE] INDEX CONCURRENTLY` em EF Core migrations com `suppressTransaction: true`; constraints PK/UNIQUE são anexadas depois com `USING INDEX`. O runner usa advisory lock, remove índice inválido/interrompido antes de recriar e mantém history EF própria por serviço. DDL usa a URL Neon direta; a aplicação usa o pooler.

### Proteções operacionais

As migrations configuram no role/database:

```sql
statement_timeout = '10s'
lock_timeout = '3s'
idle_in_transaction_session_timeout = '30s'
```

A aplicação aplica limite ainda menor de 5 segundos. Autovacuum/analyze é ajustado por tabela de escrita, com scale factors mais agressivos nas tabelas de idempotência. A integration suite força `enable_seqscan=off` e verifica `Index Only Scan` no covering index de produtos.

As migrations tentam `CREATE EXTENSION IF NOT EXISTS pg_stat_statements`. Falta de privilégio, arquivo ou suporte do provedor gera `NOTICE` em vez de abortar todo o deploy; nesse caso a extensão deve ser habilitada no control plane do Neon. O `Down` não remove a extensão, pois ela pode ser compartilhada. Planos reais ainda precisam de revisão; migrations não devem executar `EXPLAIN ANALYZE` destrutivo sobre dados produtivos.

### Paginação e N+1

- produtos: cursor opaco sobre `codigo`, ordem crescente;
- notas: cursor opaco sobre `numero`, ordem decrescente;
- APIs buscam `limit + 1`, devolvem no máximo 100, `nextCursor` e `hasMore`;
- Angular usa infinite scroll; `exhaustMap` evita duas páginas do mesmo cursor;
- a listagem EF faz duas queries set-based, não N+1.

O prompt contém dois formatos incompatíveis: uma seção exige `page/pageSize`, outra exige keyset por cursor. Foi priorizada a exigência mais específica de keyset e o fluxo de infinite scroll; portanto os parâmetros efetivos são `cursor/limit`.

### Objetivos de desempenho

São objetivos de operação, não medições de produção, pois não há deploy comprovado:

| Operação | objetivo p99 | investigação/alerta |
|---|---:|---:|
| `GET /api/produtos` | `< 50 ms` | `> 100 ms` |
| `GET /api/produtos/{id}` | `< 10 ms` | `> 30 ms` |
| `GET /api/notas` | `< 100 ms` | `> 200 ms` |
| impressão com estoque saudável | `< 500 ms` | `> 1 s` |
| `POST /api/produtos` | `< 50 ms` | `> 100 ms` |

O cenário degradado de impressão possui budget próprio de aproximadamente 13,4 segundos por causa das quatro tentativas; não deve ser misturado ao SLO de sucesso.

## Observabilidade e health

### Logs e correlação

As APIs usam JSON Console, timestamp UTC, nível, mensagem estruturada e scopes com `Service`/`CorrelationId`. O middleware registra método, path, status, duração, trace ID e cancelamento. O gateway emite access log JSON com timestamp, cliente, método, URI, status, tempo de request/upstream e correlação.

O frontend gera `X-Correlation-ID`; gateway valida ou substitui; faturamento propaga o mesmo valor ao estoque por HTTP e, na camada assíncrona *(alvo)*, persiste-o em `outbox_messages` e propaga nos headers AMQP até os consumers. Os workers de Outbox e consumo emitem logs estruturados com `CorrelationId`, `TraceId`, `MessageId`, `RoutingKey`, `Queue`, `Attempt` e `DurationMs`. O ID também entra como tag `correlation.id` no `Activity`. Valores de alta sensibilidade — JWT, service token, idempotency key, payload de negócio, senha AMQP e connection string — não são logados.

### OpenTelemetry, Prometheus, Grafana e Jaeger

Ambas APIs registram instrumentação OpenTelemetry para ASP.NET Core, HttpClient e Npgsql e expõem `/metrics` via Prometheus. Quando `OTEL_EXPORTER_OTLP_ENDPOINT` contém uma URL HTTP(S) válida, traces e métricas também são exportados por OTLP. O faturamento já adiciona:

- contador `korp.faturamento.stock.retry`;
- contador `korp.faturamento.circuit_breaker.transition`;
- gauge `korp.faturamento.circuit_breaker.state` (`0=closed`, `1=open`, `2=half-open`, `3=isolated`).

Na evolução de mensageria e tracing *(alvo)*, ambos os serviços adicionam:

- `ActivitySource` `Korp.Messaging` com spans `ActivityKind.Producer` (publicação do Outbox) e `ActivityKind.Consumer` (consumo RabbitMQ), seguindo convenções semânticas OpenTelemetry (`messaging.system=rabbitmq`, `messaging.destination.name`, `messaging.message.id`, `messaging.operation.type`) e propagação W3C (`traceparent`/`tracestate`) entre HTTP → PostgreSQL Outbox → headers AMQP → Consumers;
- medidor `Korp.Messaging` expondo:
  - `korp.messaging.published` (counter por `event_type`, `outcome`);
  - `korp.messaging.consumed` (counter por `queue`, `event_type`, `outcome`: `ack`, `duplicate`, `retry`, `dlq`);
  - `korp.messaging.processing.duration` (histogram em segundos por `queue`, `event_type`);
  - `korp.messaging.outbox.pending` (observable gauge do backlog pendente);
  - `korp.messaging.dlq` (counter por `queue`, `reason`).
- coleta do plugin `rabbitmq_prometheus` (`:15692`) no Prometheus (`job_name: rabbitmq`) para monitorar profundidade de filas, mensagens prontas/unacked, taxas de publish/deliver/ack e filas DLQ;
- container **Jaeger** no profile `observability` do Compose (`:4317` OTLP gRPC, `:4318` OTLP HTTP, `:16686` UI), configurando `OTEL_EXPORTER_OTLP_ENDPOINT` automaticamente para traces ponta a ponta sem depender de infraestrutura externa;
- novos painéis provisionados no Grafana para saúde da mensageria, backlog do Outbox, taxa de retry/DLQ e latência p99 de processamento assíncrono.

O exporter normaliza os nomes para o formato Prometheus. O profile `observability` coleta a cada 15 segundos e provisiona Grafana com disponibilidade dos dois serviços, p99 HTTP, taxa 5xx, retries/transições, estado do breaker e (na etapa de código) métricas de RabbitMQ/Outbox/DLQ. Não há Alertmanager configurado.

### Liveness e readiness

- `/health`: somente processo; não consulta rede/DB e serve ao `HEALTHCHECK` binário da imagem de runtime.
- `/ready`: checks PostgreSQL, Redis e RabbitMQ *(alvo)* em paralelo, deadline 5 s. PostgreSQL falho retorna `503` RFC 7807; somente Redis e/ou RabbitMQ falho retorna `200` com `status=degraded`, pois o PostgreSQL continua garantindo consistência e o Transactional Outbox absorve eventos até o retorno do broker.
- `/metrics`: scrape Prometheus protegido por `X-Gateway-Token`; o profile local fornece o segredo ao Prometheus por config do Compose.

Redis não guarda estado de idempotência nem é cache de negócio nesta versão; por isso a degradação é segura. Se cache de saldo for adicionado, deve ser cache-aside com TTL e invalidação após toda mutação, mantendo PostgreSQL como source of truth.

## API Gateway e escalabilidade

O nginx possui locations exatas e por prefixo para não perder `POST/GET /api/notas`. `auth_request` é separado por domínio: a indisponibilidade intencional do estoque não bloqueia autenticação da impressão antes de Polly. Respostas de auth/rate são RFC 7807, e preflight CORS não consome auth. Depois do subrequest, o gateway sobrescreve o header interno de confiança nas rotas de negócio; os subrequests de autenticação o removem. Upstreams usam zona compartilhada e resolução DNS dinâmica com validade de 10 segundos: Docker aponta para `127.0.0.11:53` e Fly para `[fdaa::3]:53`, permitindo trocar IPs internos sem reiniciar o gateway.

O rate limit usa memória local do worker/instância. Com múltiplas réplicas do gateway, o limite efetivo pode multiplicar; produção de maior escala exigiria Redis/API management para quota global. A validação via subrequest também adiciona uma chamada interna por request, em troca de não duplicar lógica JWT no nginx.

## Docker, CI/CD e segurança de supply chain

### Containers

- APIs: build/publish multi-stage no SDK 8 e runtime `aspnet:8.0-noble` com `apt-get dist-upgrade` para patches de segurança (ex.: `libc6`), UID 10001 e healthcheck pelo próprio binário;
- frontend: `node:20.19-alpine` para dependencies/build, target `dev` com hot reload e nginx não-root na produção, gzip, SPA fallback e headers;
- gateway: nginx não-root, template materializado em `/tmp`, healthcheck e config testada com `nginx -t`;
- migrações: imagens/jobs separados localmente; no Fly, executáveis entram na imagem e rodam em `release_command`.

### CI

`ci.yml` dispara em pull request e push para `main`, com concurrency/cancel-in-progress. Jobs cobrem:

- `dotnet format --verify-no-changes` e Angular ESLint;
- build .NET com warnings como erros;
- testes unitários/contrato/integração usando PostgreSQL 16 e Redis 7 nativos;
- gates independentes de 80% para cobertura backend e Angular;
- migrations reais nos bancos de CI;
- build das imagens estoque, faturamento, frontend e gateway com cache GHA;
- Trivy de filesystem e imagens, SARIF para GitHub Security e gate bloqueante para HIGH/CRITICAL.

Na validação local final, o frontend passou lint, audit completo/produção sem vulnerabilidades, `70/70` testes e cobertura global: statements `98,06%` (`456/465`), branches `90,57%` (`173/191`), funções `100%` (`165/165`) e linhas `97,88%` (`416/425`). Os builds Angular `production`, `staging` e `docker` passaram sem incluir segredo/banner de desenvolvimento nos bundles publicados. No backend, builds Release sem warnings e `142/142` testes passaram (`69` estoque e `73` faturamento), incluindo `24` cenários PostgreSQL reais na validação do schema; o único probe Redis local foi pulado porque o daemon Docker estava indisponível, enquanto o CI fornece Redis 7 nativo. A cobertura combinada das linhas de produção foi `81,22%` (`3252/4004`). Após a conversão, o `dotnet-ef` descobriu 13/20 migrations, gerou os scripts e confirmou os dois model snapshots sem mudanças pendentes; o CI versionado executa `up` duas vezes, rollback completo e novo `up` no PostgreSQL 16. Isso evidencia execução local e controles versionados, não um check remoto verde.

`security-weekly.yml` repete varredura de repositório/imagens toda segunda-feira. Dependabot atualiza npm, NuGet, Docker e Actions; `CODEOWNERS` define os responsáveis iniciais. Branch protection/review obrigatório precisa ser ativado no GitHub e não é garantido apenas pelo arquivo.

### CD

`cd-prod.yml` é acionado por `workflow_dispatch`: exige um SHA, confirmação literal `DEPLOY`, verifica que o commit pertence a `main` e que existe uma execução bem-sucedida de `ci.yml` para o mesmo SHA. Só então mantém a ordem:

```text
estoque → /ready → faturamento → /ready → gateway → /health → Vercel → smoke
```

`cd-staging.yml` é acionado manualmente via `workflow_dispatch` e mantém a ordem equivalente, usando os três `fly.staging.toml` e um projeto Vercel estável compilado com `ANGULAR_CONFIGURATION=staging`. Seu grupo de concorrência cancela deploy antigo; o de produção não cancela uma entrega iniciada. Protection rules dos environments podem exigir aprovação adicional além do disparo manual.

Os workflows fixam `superfly/flyctl-actions/setup-flyctl@1.6` e `flyctl 0.4.76`, evitando mudança silenciosa da ferramenta entre execuções. Antes de cada backend, validam e fazem stage das strings pooled/diretas, Redis, segredo JWT e dois tokens S2S: `*_DATABASE_URL` de runtime mapeiam para `ConnectionStrings__Postgres`; as URLs de migration mantêm `*_MIGRATION_DATABASE_URL`; Redis vira `Redis__ConnectionString`; o token faturamento→estoque vira `ServiceAuth__BillingToken` ou `Services__EstoqueServiceToken`; e o segredo gateway→APIs mantém o nome `GATEWAY_SERVICE_TOKEN` nos três apps. Produção usa secrets sem prefixo, variables com nomes das apps e overrides opcionais de health. Staging usa `STAGING_GATEWAY_SERVICE_TOKEN` e o restante do conjunto separado `STAGING_*`, além de `VERCEL_STAGING_PROJECT_ID`, evitando compartilhar banco/token com produção.

Depois de health/readiness, o job do gateway instala Node 20.19, cria no runner um JWT efêmero de smoke e consulta as duas listagens autenticadas. O teste também compara o `X-Correlation-ID` enviado/recebido e executa `OPTIONS` com a origem exata de cada SPA, falhando se o header CORS divergir. Somente então o respectivo projeto Vercel é publicado e recebe um smoke HTTP final. Em produção, são testados a URL retornada pela action e o host canônico; o header CSP deste último precisa incluir `https://korp-api-gateway.fly.dev`.

O disparo manual e a palavra de confirmação estão versionados no workflow; reviewers obrigatórios do environment continuam sendo uma configuração externa recomendada. A existência dos workflows/configurações não prova execução; nenhum deploy/URL ativa é inferido desses arquivos.

A estratégia compatível é GitHub Flow: branch curta → pull request → CI/review → merge em `main` → CD. A proteção de `main`, número de approvals e exigência de CODEOWNERS são controles do GitHub e precisam ser ativados fora do YAML.

## Pontos únicos de falha (SPOF)

| Componente | Estado desta configuração econômica | Mitigação implementada | Hardening para produção |
|---|---|---|---|
| PostgreSQL | um endpoint lógico por serviço | bancos separados, pool 5, timeout/readiness | HA/read replica conforme plano Neon, backup/PITR e teste de restore |
| API Gateway | uma máquina Fly, com mínimo 0 | stateless, healthcheck e wake-up pelo Fly Proxy público | 2+ máquinas/regiões e rate limit distribuído |
| estoque-service | uma máquina sempre iniciada (`min=1`) | breaker no faturamento, idempotência e readiness | 2+ réplicas e capacidade por zona/região |
| faturamento-service | uma máquina sempre iniciada (`min=1`) | stateless, idempotência persistida e readiness | 2+ réplicas e teste de concorrência multi-instância |
| Redis | instância externa | soft dependency, startup lazy e readiness degraded | serviço HA se passar a guardar cache relevante |
| RabbitMQ *(alvo)* | nó único local / instância gerenciada | Transactional Outbox no PostgreSQL, Publisher Confirms, ACK manual, DLQ e readiness degraded | cluster multi-nó com quorum queues, TLS (`amqps://`) e alertas de profundidade de fila/DLQ |
| DNS/service discovery | Fly `.internal` | resolver dinâmico do gateway com TTL 10 s; retry do cliente interno para transitórios | monitoramento DNS/multi-região e alerta por erro de resolução |
| CI/CD credentials | secrets GitHub/Fly/Vercel | nenhum segredo no repositório | rotação, OIDC onde suportado e menor privilégio |

Esta configuração minimalista privilegia baixo custo, não elimina todos os SPOFs. A premissa do enunciado sobre Fly.io gratuito está desatualizada: para novas organizações, a documentação atual oferece somente [trial limitado](https://fly.io/docs/about/free-trial/) e cobrança conforme [pricing](https://fly.io/docs/about/pricing/); allowances gratuitas são legadas. Estoque/faturamento precisam de `min_machines_running=1`, pois `.internal` só alcança máquinas iniciadas, logo há custo contínuo. O gateway público mantém mínimo 0 e pode ser acordado pelo Fly Proxy. Flycast permitiria autostop em apps privados, mas exige configuração de IP/roteamento e revisão de `force_https`. Não se afirma primary/read replica ou PgBouncer auto-hospedado. Para aplicação, usa-se o endpoint pooler do Neon; migrations usam o endpoint direto.

## Matriz de trade-offs de System Design

| Decisão | Benefício | Custo/risco | Mitigação/critério |
|---|---|---|---|
| Microsserviços e DB por serviço | autonomia, isolamento e deploy independente | consistência distribuída e mais operação | snapshots, IDs sem FK cruzada, idempotência e transações locais |
| Gateway obrigatório | uma entrada para JWT/CORS/rate/headers; backend rejeita bypass direto | latência, subrequest, novo componente crítico e segredo adicional | credencial gateway→API rotacionável, healthcheck, stateless e auth separado por domínio |
| HTTP síncrono faturamento → estoque | confirmação imediata e fluxo simples | acoplamento de disponibilidade/latência | timeout, retry, breaker e `503` recuperável |
| Mensageria híbrida com RabbitMQ *(alvo)* | desacoplamento temporal, amortecimento de pico, reconciliação automática e eventos de domínio sem quebrar contratos HTTP | consistência eventual no caminho async, mais infraestrutura (broker + Outbox/Inbox) | Transactional Outbox (`FOR UPDATE SKIP LOCKED`), Inbox por `message_id`, retry escalonado (`1s`/`5s`/`30s`), DLQ e degradação segura |
| `RabbitMQ.Client` nativo *(alvo)* | topologia explícita, controle total de ACK/TTL/DLQ/timeouts/métricas e alinhamento ao estilo do repo | mais código de infraestrutura que MassTransit | abstração limpa e testável por unidade e integração com broker real |
| EF Core nos dois serviços | LINQ produtivo, queries tipadas e uma unidade de persistência consistente | tracking/tradução pode ocultar SQL | `AsNoTracking`, `ExecuteUpdateAsync`, SQL inspecionável e testes PostgreSQL |
| SQL relacional via EF no lote de estoque | mantém locks/idempotência explícitos sem um segundo mecanismo de repositório | parte do fluxo não cabe no LINQ portável | parâmetros interpolados pelo provider, transação curta e integration tests |
| Npgsql direto somente em infraestrutura especializada | advisory lock, probes e impressão já auditada | duas APIs de acesso no faturamento | encapsulamento por repositório/manager e testes de integração |
| EF Core Migrations com SQL PostgreSQL explícito | atende o requisito formal, preserva DDL concorrente e runner separado | parte das migrations não é inferida automaticamente do modelo | model snapshot, integration tests, history única e comandos reparáveis |
| Optimistic lock no produto | evita lost update/lock de usuário | conflito exige reload | `version`, `expectedVersion` e `409` estável |
| Lock pessimista ordenado no lote | atomicidade multi-item | contenção/deadlock possível | ordem UUID, transação curta e timeouts |
| Keyset | custo estável e menos anomalias que OFFSET | sem salto para página N | cursor opaco e infinite scroll |
| Duas queries EF por página | evita N+1 e cartesian explosion | round-trip extra | número fixo de queries, índice de FK |
| Soft delete de produto | histórico/referência preservados | tabela cresce e filtro é obrigatório | repositório central, índices parciais e autovacuum |
| Sequence para NF | unicidade concorrente simples | lacunas em rollback | aceitar número único/monótono, não prometer gapless |
| Idempotência PostgreSQL | resiste a restart e resposta perdida | escrita, locks e retenção | hash, lease, índices e replay persistido |
| Sem 2PC | menor complexidade e compatibilidade com serviços gerenciados | janela estoque commitado/nota aberta | chave downstream determinística e operação retomável |
| Redis opcional | falha do cache não derruba negócio | sem ganho de cache nesta versão | PostgreSQL como source of truth; introduzir cache só com métrica |
| Pool máximo 5 | respeita o orçamento de conexões Neon | fila sob pico | backpressure/timeouts e cálculo por réplica |
| Angular 20 em vez do scaffold 17 | elimina findings altos e permanece dentro de 17+ | salto de majors e Node mínimo 20.19 | migração incremental, pins exatos, 70 testes, lint/audit e três builds |
| Angular signals + RxJS | UI simples e async cancelável | dois modelos reativos | signals locais, Observables apenas em fronteiras async |
| Angular Material | acessibilidade e velocidade | bundle/visual genérico | imports seletivos, lazy loading e tema |
| JWT HS256 | simples e stateless | segredo compartilhado e revogação difícil | issuer/audience/algoritmo estritos; IdP/JWKS em produção |
| Tokens S2S separados | JWT público não contorna gateway nem autoriza operações internas do estoque | rotação/distribuição de dois secrets | escopos distintos, comparação constante e secrets centralizados |
| Fly + tiers econômicos Neon/Upstash | setup rápido e serviços gerenciados | Fly é cobrado após trial; dois backends ficam ativos, além de quotas/SPOFs | orçamento explícito, pool 5, readiness; avaliar Flycast ou outra rede privada |
| OpenTelemetry + Prometheus + Jaeger *(alvo)* | padrões abertos, métricas e traces distribuídos ponta a ponta (HTTP + PostgreSQL + RabbitMQ) | mais componentes e cardinalidade | tags controladas, profile opcional, `rabbitmq_prometheus` e dashboards provisionados |

## Limitações e próximos passos

1. Não há deploy nem URL ativa: em 16/08/2026, os três hosts Fly não resolvem DNS e a origem Vercel prevista responde `404`.
2. Não há IdP/emissor de JWT, refresh token, revogação nem RBAC de usuário; produção deve usar OIDC/JWKS e tokens curtos.
3. Os `fly.toml` mantêm uma única máquina sempre ativa para cada backend e não configuram multi-região/read replica; isso evita falha de wake-up em `.internal`, mas não é HA e gera custo contínuo.
4. Os serviços Fly possuem `http_service` público para health/deploy. As rotas de negócio e métricas rejeitam acesso sem o segredo do gateway, e a SPA usa apenas o gateway; isolamento de rede total ainda exigiria apps privados/firewall e um plano operacional específico.
5. **Implementação da etapa de mensageria e tracing *(próximo passo imediato)*:** a especificação híbrida de RabbitMQ (`Outbox/Inbox`, `POST /api/notas/{id}/imprimir-async`, retry TTL, DLQ, reconciliação), métricas `Korp.Messaging`/`rabbitmq_prometheus` e container Jaeger no profile `observability` está documentada e pronta para implementação no código, migrations, Compose e suíte de testes.
6. Idempotência expirada é removida ao reuso; falta um job periódico de limpeza global (que também poderá limpar registros antigos de `outbox_messages`/`inbox_messages`).
7. Redis ainda não implementa cache de saldo; tratá-lo como opcional evita uma dependência dura sem benefício.
8. A API usa `cursor/limit`, não os parâmetros literais `page/pageSize`, para atender keyset/infinite scroll exigidos em outra seção do enunciado.
9. As migrations são gerenciadas pelo EF Core, mas índices concorrentes, constraints PostgreSQL e configurações de role continuam em SQL explícito; gerar migrations futuras exige revisar o SQL produzido antes do deploy.
10. SLOs e dashboards existem como objetivos/visualização local, mas não há Alertmanager, on-call, histórico de produção ou evidência de SLO medido.
11. Staging e produção possuem workflows separados e secrets isolados, mas nenhum run/deploy foi comprovado; os hosts configurados não devem ser apresentados como ambientes ativos.
12. A opção de inteligência artificial era diferencial opcional e não foi implementada, evitando custo/risco fora do núcleo fiscal.
13. O runtime .NET `8.0-noble` atualizado mantém patches de segurança do SO após o fim do suporte oficial de imagens chiseled do .NET 8, porém o objetivo antigo de imagem Go abaixo de 20 MB não se aplica diretamente; os tamanhos finais não foram medidos porque o daemon Docker local estava indisponível.
14. Até a implementação do `OutboxPublisherWorker` e da reconciliação assíncrona especificados acima, a recuperação de uma claim `PROCESSING` com lease vencido/liberado ainda depende de repetir a impressão. Ignorar apenas `locked_until` em update/delete continua sendo inseguro, pois a baixa remota pode já ter sido confirmada.
15. O `vercel.json` é compartilhado e sua CSP permite os gateways de produção e staging no `connect-src`; o build escolhe apenas um endpoint e os secrets são isolados, mas configurações de header por projeto/domínio reduziriam ainda mais a comunicação cross-environment.
