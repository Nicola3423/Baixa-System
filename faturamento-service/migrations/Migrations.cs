using Faturamento.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;
using EfDbContext = Microsoft.EntityFrameworkCore.Infrastructure.DbContextAttribute;
using EfMigration = Microsoft.EntityFrameworkCore.Migrations.MigrationAttribute;

namespace Faturamento.Migrations;

/// <summary>
/// Adapts the SQL-first PostgreSQL migrations to EF Core's migration contract.
/// Statements containing CONCURRENTLY run outside the migration transaction,
/// as required by PostgreSQL.
/// </summary>
public abstract class Migration : Microsoft.EntityFrameworkCore.Migrations.Migration
{
    private MigrationBuilder? _migrationBuilder;

    protected SqlExecutor Execute => new(() =>
        _migrationBuilder ?? throw new InvalidOperationException(
            "The migration SQL executor is outside an EF Core migration operation."));

    public abstract void Up();

    public abstract void Down();

    protected sealed override void Up(MigrationBuilder migrationBuilder)
    {
        _migrationBuilder = migrationBuilder;
        try
        {
            Up();
        }
        finally
        {
            _migrationBuilder = null;
        }
    }

    protected sealed override void Down(MigrationBuilder migrationBuilder)
    {
        _migrationBuilder = migrationBuilder;
        try
        {
            Down();
        }
        finally
        {
            _migrationBuilder = null;
        }
    }
}

public sealed class SqlExecutor(Func<MigrationBuilder> getMigrationBuilder)
{
    public void Sql(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        getMigrationBuilder().Sql(
            sql,
            suppressTransaction: sql.Contains(
                "CONCURRENTLY",
                StringComparison.OrdinalIgnoreCase));
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010001_CreateFaturamentoTables")]
public sealed class M00001CreateFaturamentoTables : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE SEQUENCE notas_fiscais_numero_seq
            AS BIGINT START WITH 1 INCREMENT BY 1 MINVALUE 1
            NO MAXVALUE CACHE 1 NO CYCLE;

        CREATE TABLE notas_fiscais (
            id UUID NOT NULL DEFAULT gen_random_uuid(),
            numero BIGINT NOT NULL DEFAULT nextval('notas_fiscais_numero_seq'),
            status VARCHAR(10) NOT NULL DEFAULT 'ABERTA',
            created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            fechada_at TIMESTAMPTZ NULL,
            CONSTRAINT ck_notas_fiscais_numero_positive CHECK (numero > 0),
            CONSTRAINT ck_notas_fiscais_status CHECK (status IN ('ABERTA', 'FECHADA')),
            CONSTRAINT ck_notas_fiscais_fechamento CHECK (
                (status = 'ABERTA' AND fechada_at IS NULL)
                OR (status = 'FECHADA' AND fechada_at IS NOT NULL)
            )
        );

        ALTER SEQUENCE notas_fiscais_numero_seq OWNED BY notas_fiscais.numero;

        CREATE TABLE itens_nota_fiscal (
            id UUID NOT NULL DEFAULT gen_random_uuid(),
            nota_fiscal_id UUID NOT NULL,
            produto_id UUID NOT NULL,
            produto_codigo VARCHAR(64) NOT NULL,
            produto_descricao VARCHAR(255) NOT NULL,
            quantidade INTEGER NOT NULL,
            created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            CONSTRAINT ck_itens_nota_fiscal_codigo_not_blank CHECK (btrim(produto_codigo) <> ''),
            CONSTRAINT ck_itens_nota_fiscal_descricao_not_blank CHECK (btrim(produto_descricao) <> ''),
            CONSTRAINT ck_itens_nota_fiscal_quantidade_positive CHECK (quantidade > 0)
        );

        CREATE TABLE idempotency_keys (
            scope VARCHAR(100) NOT NULL,
            idempotency_key VARCHAR(255) NOT NULL,
            request_hash VARCHAR(64) NOT NULL,
            status VARCHAR(16) NOT NULL DEFAULT 'PROCESSING',
            response_status SMALLINT NULL,
            response_headers JSONB NULL,
            response_body JSONB NULL,
            resource_id UUID NULL,
            locked_until TIMESTAMPTZ NULL,
            created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            expires_at TIMESTAMPTZ NOT NULL DEFAULT (CURRENT_TIMESTAMP + INTERVAL '24 hours'),
            CONSTRAINT ck_idempotency_keys_scope_not_blank CHECK (btrim(scope) <> ''),
            CONSTRAINT ck_idempotency_keys_key_not_blank CHECK (btrim(idempotency_key) <> ''),
            CONSTRAINT ck_idempotency_keys_request_hash CHECK (request_hash ~ '^[[:xdigit:]]{64}$'),
            CONSTRAINT ck_idempotency_keys_status CHECK (status IN ('PROCESSING', 'COMPLETED', 'FAILED')),
            CONSTRAINT ck_idempotency_keys_response_status
                CHECK (response_status IS NULL OR response_status BETWEEN 100 AND 599),
            CONSTRAINT ck_idempotency_keys_completed_response
                CHECK (status <> 'COMPLETED' OR response_status IS NOT NULL),
            CONSTRAINT ck_idempotency_keys_expiration CHECK (expires_at > created_at)
        );

        COMMENT ON SEQUENCE notas_fiscais_numero_seq IS
            'Fonte unica da numeracao de notas fiscais em ambiente distribuido.';
        COMMENT ON COLUMN itens_nota_fiscal.produto_id IS
            'Identificador externo do produto; nao ha FK entre bancos de microsservicos.';
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE IF EXISTS idempotency_keys;
        DROP TABLE IF EXISTS itens_nota_fiscal;
        DROP TABLE IF EXISTS notas_fiscais;
        DROP SEQUENCE IF EXISTS notas_fiscais_numero_seq;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010002_CreateNotasPkIndex")]
public sealed class M00002CreateNotasPkIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS notas_fiscais_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY notas_fiscais_pkey ON notas_fiscais (id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS notas_fiscais_pkey;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010003_AttachNotasPk")]
public sealed class M00003AttachNotasPk : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'notas_fiscais_pkey'
                  AND conrelid = 'public.notas_fiscais'::regclass
            ) THEN
                ALTER TABLE notas_fiscais
                    ADD CONSTRAINT notas_fiscais_pkey
                    PRIMARY KEY USING INDEX notas_fiscais_pkey;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("""
            ALTER TABLE notas_fiscais DROP CONSTRAINT IF EXISTS notas_fiscais_pkey;
            """);
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS notas_fiscais_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY notas_fiscais_pkey ON notas_fiscais (id);
            """);
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010004_CreateNotasNumeroIndex")]
public sealed class M00004CreateNotasNumeroIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS notas_fiscais_numero_key;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY notas_fiscais_numero_key ON notas_fiscais (numero);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS notas_fiscais_numero_key;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010005_AttachNotasNumeroUnique")]
public sealed class M00005AttachNotasNumeroUnique : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'notas_fiscais_numero_key'
                  AND conrelid = 'public.notas_fiscais'::regclass
            ) THEN
                ALTER TABLE notas_fiscais
                    ADD CONSTRAINT notas_fiscais_numero_key
                    UNIQUE USING INDEX notas_fiscais_numero_key;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("""
            ALTER TABLE notas_fiscais DROP CONSTRAINT IF EXISTS notas_fiscais_numero_key;
            """);
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS notas_fiscais_numero_key;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY notas_fiscais_numero_key ON notas_fiscais (numero);
            """);
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010006_CreateNotasAbertasIndex")]
public sealed class M00006CreateNotasAbertasIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS idx_notas_fiscais_status_aberta;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY idx_notas_fiscais_status_aberta
                ON notas_fiscais (status) WHERE status = 'ABERTA';
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idx_notas_fiscais_status_aberta;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010007_CreateItensPkIndex")]
public sealed class M00007CreateItensPkIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS itens_nota_fiscal_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY itens_nota_fiscal_pkey ON itens_nota_fiscal (id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS itens_nota_fiscal_pkey;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010008_AttachItensPk")]
public sealed class M00008AttachItensPk : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'itens_nota_fiscal_pkey'
                  AND conrelid = 'public.itens_nota_fiscal'::regclass
            ) THEN
                ALTER TABLE itens_nota_fiscal
                    ADD CONSTRAINT itens_nota_fiscal_pkey
                    PRIMARY KEY USING INDEX itens_nota_fiscal_pkey;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("""
            ALTER TABLE itens_nota_fiscal DROP CONSTRAINT IF EXISTS itens_nota_fiscal_pkey;
            """);
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS itens_nota_fiscal_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY itens_nota_fiscal_pkey ON itens_nota_fiscal (id);
            """);
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010009_CreateItensNotaIndex")]
public sealed class M00009CreateItensNotaIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS idx_itens_nota_fiscal_nota_id;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY idx_itens_nota_fiscal_nota_id
                ON itens_nota_fiscal (nota_fiscal_id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idx_itens_nota_fiscal_nota_id;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010010_CreateItensProdutoIndex")]
public sealed class M00010CreateItensProdutoIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS idx_itens_nota_fiscal_produto_id;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY idx_itens_nota_fiscal_produto_id
                ON itens_nota_fiscal (produto_id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idx_itens_nota_fiscal_produto_id;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010011_CreateIdempotencyPkIndex")]
public sealed class M00011CreateIdempotencyPkIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS idempotency_keys_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY idempotency_keys_pkey
                ON idempotency_keys (scope, idempotency_key);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idempotency_keys_pkey;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010012_AttachIdempotencyPk")]
public sealed class M00012AttachIdempotencyPk : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'idempotency_keys_pkey'
                  AND conrelid = 'public.idempotency_keys'::regclass
            ) THEN
                ALTER TABLE idempotency_keys
                    ADD CONSTRAINT idempotency_keys_pkey
                    PRIMARY KEY USING INDEX idempotency_keys_pkey;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("""
            ALTER TABLE idempotency_keys DROP CONSTRAINT IF EXISTS idempotency_keys_pkey;
            """);
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS idempotency_keys_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY idempotency_keys_pkey
                ON idempotency_keys (scope, idempotency_key);
            """);
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010013_CreateIdempotencyExpiryIndex")]
public sealed class M00013CreateIdempotencyExpiryIndex : Migration
{
    public override void Up()
    {
        Execute.Sql(
            "DROP INDEX CONCURRENTLY IF EXISTS idx_idempotency_keys_expires_at;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY idx_idempotency_keys_expires_at
                ON idempotency_keys (expires_at);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idx_idempotency_keys_expires_at;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010014_CreateIdempotencyLockIndex")]
public sealed class M00014CreateIdempotencyLockIndex : Migration
{
    public override void Up()
    {
        Execute.Sql(
            "DROP INDEX CONCURRENTLY IF EXISTS idx_idempotency_keys_processing_locked_until;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY idx_idempotency_keys_processing_locked_until
                ON idempotency_keys (locked_until) WHERE status = 'PROCESSING';
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idx_idempotency_keys_processing_locked_until;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010015_AddFaturamentoForeignKeys")]
public sealed class M00015AddFaturamentoForeignKeys : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE itens_nota_fiscal
            ADD CONSTRAINT fk_itens_nota_fiscal_nota_fiscal
            FOREIGN KEY (nota_fiscal_id) REFERENCES notas_fiscais (id)
            ON UPDATE RESTRICT ON DELETE RESTRICT;
        """);

    public override void Down() => Execute.Sql("""
        ALTER TABLE itens_nota_fiscal
            DROP CONSTRAINT IF EXISTS fk_itens_nota_fiscal_nota_fiscal;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010016_ConfigureRoleTimeouts")]
public sealed class M00016ConfigureRoleTimeouts : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            EXECUTE format(
                'ALTER ROLE %I IN DATABASE %I SET statement_timeout = %L',
                CURRENT_USER, CURRENT_DATABASE(), '10s');
            EXECUTE format(
                'ALTER ROLE %I IN DATABASE %I SET lock_timeout = %L',
                CURRENT_USER, CURRENT_DATABASE(), '3s');
        END
        $$;
        """);

    public override void Down() => Execute.Sql("""
        DO $$
        BEGIN
            EXECUTE format(
                'ALTER ROLE %I IN DATABASE %I RESET statement_timeout',
                CURRENT_USER, CURRENT_DATABASE());
            EXECUTE format(
                'ALTER ROLE %I IN DATABASE %I RESET lock_timeout',
                CURRENT_USER, CURRENT_DATABASE());
        END
        $$;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010017_CreateProcessingResourceClaimIndex")]
public sealed class M00017CreateProcessingResourceClaimIndex : Migration
{
    public override void Up()
    {
        Execute.Sql(
            "DROP INDEX CONCURRENTLY IF EXISTS ux_idempotency_keys_processing_resource;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY ux_idempotency_keys_processing_resource
                ON idempotency_keys (scope, resource_id)
                WHERE status = 'PROCESSING'
                  AND resource_id IS NOT NULL;
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS ux_idempotency_keys_processing_resource;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010018_ConfigureIdleTransactionTimeout")]
public sealed class M00018ConfigureIdleTransactionTimeout : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            EXECUTE format(
                'ALTER ROLE %I IN DATABASE %I SET idle_in_transaction_session_timeout = %L',
                CURRENT_USER, CURRENT_DATABASE(), '30s');
        END
        $$;
        """);

    public override void Down() => Execute.Sql("""
        DO $$
        BEGIN
            EXECUTE format(
                'ALTER ROLE %I IN DATABASE %I RESET idle_in_transaction_session_timeout',
                CURRENT_USER, CURRENT_DATABASE());
        END
        $$;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010019_TuneBillingAutovacuum")]
public sealed class M00019TuneBillingAutovacuum : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE notas_fiscais SET (
            autovacuum_vacuum_scale_factor = 0.05,
            autovacuum_analyze_scale_factor = 0.02,
            autovacuum_vacuum_threshold = 50,
            autovacuum_analyze_threshold = 50
        );
        ALTER TABLE itens_nota_fiscal SET (
            autovacuum_vacuum_scale_factor = 0.05,
            autovacuum_analyze_scale_factor = 0.02,
            autovacuum_vacuum_threshold = 50,
            autovacuum_analyze_threshold = 50
        );
        ALTER TABLE idempotency_keys SET (
            autovacuum_vacuum_scale_factor = 0.02,
            autovacuum_analyze_scale_factor = 0.01,
            autovacuum_vacuum_threshold = 20,
            autovacuum_analyze_threshold = 20
        );
        """);

    public override void Down() => Execute.Sql("""
        ALTER TABLE notas_fiscais RESET (
            autovacuum_vacuum_scale_factor,
            autovacuum_analyze_scale_factor,
            autovacuum_vacuum_threshold,
            autovacuum_analyze_threshold
        );
        ALTER TABLE itens_nota_fiscal RESET (
            autovacuum_vacuum_scale_factor,
            autovacuum_analyze_scale_factor,
            autovacuum_vacuum_threshold,
            autovacuum_analyze_threshold
        );
        ALTER TABLE idempotency_keys RESET (
            autovacuum_vacuum_scale_factor,
            autovacuum_analyze_scale_factor,
            autovacuum_vacuum_threshold,
            autovacuum_analyze_threshold
        );
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20260813010020_EnablePgStatStatements")]
public sealed class M00020EnablePgStatStatements : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            BEGIN
                CREATE EXTENSION IF NOT EXISTS pg_stat_statements;
            EXCEPTION
                WHEN insufficient_privilege OR feature_not_supported OR undefined_file THEN
                    RAISE NOTICE
                        'pg_stat_statements was not enabled; configure it in the PostgreSQL provider control plane.';
            END;
        END
        $$;
        """);

    // Extensions can be shared by multiple applications in the same database.
    // A rollback must never remove an extension it may not own exclusively.
    public override void Down() => Execute.Sql("SELECT 1;");
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261211010021_CreateMessagingOutboxInboxTables")]
public sealed class M00021CreateMessagingOutboxInboxTables : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE outbox_messages (
            id UUID NOT NULL DEFAULT gen_random_uuid(),
            event_type VARCHAR(128) NOT NULL,
            routing_key VARCHAR(128) NOT NULL,
            aggregate_id UUID NOT NULL,
            payload JSONB NOT NULL,
            correlation_id VARCHAR(128) NOT NULL,
            traceparent VARCHAR(128) NULL,
            tracestate VARCHAR(512) NULL,
            status VARCHAR(16) NOT NULL DEFAULT 'PENDING',
            attempts INTEGER NOT NULL DEFAULT 0,
            next_attempt_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            published_at TIMESTAMPTZ NULL,
            last_error TEXT NULL,
            CONSTRAINT ck_outbox_messages_event_type_not_blank CHECK (btrim(event_type) <> ''),
            CONSTRAINT ck_outbox_messages_routing_key_not_blank CHECK (btrim(routing_key) <> ''),
            CONSTRAINT ck_outbox_messages_status CHECK (status IN ('PENDING', 'PUBLISHED', 'FAILED')),
            CONSTRAINT ck_outbox_messages_attempts_non_negative CHECK (attempts >= 0)
        );

        CREATE TABLE inbox_messages (
            message_id UUID NOT NULL,
            consumer VARCHAR(128) NOT NULL,
            event_type VARCHAR(128) NOT NULL,
            correlation_id VARCHAR(128) NOT NULL,
            received_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            processed_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            CONSTRAINT ck_inbox_messages_consumer_not_blank CHECK (btrim(consumer) <> ''),
            CONSTRAINT ck_inbox_messages_event_type_not_blank CHECK (btrim(event_type) <> '')
        );
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE IF EXISTS inbox_messages;
        DROP TABLE IF EXISTS outbox_messages;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261211010022_CreateOutboxPkIndex")]
public sealed class M00022CreateOutboxPkIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS outbox_messages_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY outbox_messages_pkey ON outbox_messages (id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS outbox_messages_pkey;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261211010023_AttachOutboxPk")]
public sealed class M00023AttachOutboxPk : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'outbox_messages_pkey'
                  AND conrelid = 'public.outbox_messages'::regclass
            ) THEN
                ALTER TABLE outbox_messages
                    ADD CONSTRAINT outbox_messages_pkey
                    PRIMARY KEY USING INDEX outbox_messages_pkey;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("ALTER TABLE outbox_messages DROP CONSTRAINT IF EXISTS outbox_messages_pkey;");
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS outbox_messages_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY outbox_messages_pkey ON outbox_messages (id);
            """);
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261211010024_CreateOutboxPendingIndex")]
public sealed class M00024CreateOutboxPendingIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS idx_outbox_messages_pending;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY idx_outbox_messages_pending
                ON outbox_messages (next_attempt_at, created_at)
                WHERE status = 'PENDING';
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idx_outbox_messages_pending;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261211010025_CreateInboxPkIndex")]
public sealed class M00025CreateInboxPkIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS inbox_messages_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY inbox_messages_pkey ON inbox_messages (message_id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS inbox_messages_pkey;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261211010026_AttachInboxPk")]
public sealed class M00026AttachInboxPk : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'inbox_messages_pkey'
                  AND conrelid = 'public.inbox_messages'::regclass
            ) THEN
                ALTER TABLE inbox_messages
                    ADD CONSTRAINT inbox_messages_pkey
                    PRIMARY KEY USING INDEX inbox_messages_pkey;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("ALTER TABLE inbox_messages DROP CONSTRAINT IF EXISTS inbox_messages_pkey;");
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS inbox_messages_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY inbox_messages_pkey ON inbox_messages (message_id);
            """);
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261211010027_TuneMessagingAutovacuum")]
public sealed class M00027TuneMessagingAutovacuum : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE outbox_messages SET (
            autovacuum_vacuum_scale_factor = 0.02,
            autovacuum_analyze_scale_factor = 0.01,
            autovacuum_vacuum_threshold = 20,
            autovacuum_analyze_threshold = 20
        );
        ALTER TABLE inbox_messages SET (
            autovacuum_vacuum_scale_factor = 0.02,
            autovacuum_analyze_scale_factor = 0.01,
            autovacuum_vacuum_threshold = 20,
            autovacuum_analyze_threshold = 20
        );
        """);

    public override void Down() => Execute.Sql("""
        ALTER TABLE outbox_messages RESET (
            autovacuum_vacuum_scale_factor,
            autovacuum_analyze_scale_factor,
            autovacuum_vacuum_threshold,
            autovacuum_analyze_threshold
        );
        ALTER TABLE inbox_messages RESET (
            autovacuum_vacuum_scale_factor,
            autovacuum_analyze_scale_factor,
            autovacuum_vacuum_threshold,
            autovacuum_analyze_threshold
        );
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261212010028_CreateProdutosCatalogoTable")]
public sealed class M00028CreateProdutosCatalogoTable : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE IF NOT EXISTS produtos_catalogo (
            id uuid NOT NULL,
            codigo character varying(64) NOT NULL,
            descricao character varying(200) NOT NULL,
            ativo boolean NOT NULL DEFAULT true,
            versao bigint NOT NULL,
            atualizado_em timestamp with time zone NOT NULL DEFAULT clock_timestamp()
        );
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE IF EXISTS produtos_catalogo;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261212010029_CreateProdutosCatalogoPkIndex")]
public sealed class M00029CreateProdutosCatalogoPkIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS produtos_catalogo_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY produtos_catalogo_pkey ON produtos_catalogo (id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS produtos_catalogo_pkey;
        """);
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261212010030_AttachProdutosCatalogoPk")]
public sealed class M00030AttachProdutosCatalogoPk : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'produtos_catalogo_pkey'
                  AND conrelid = 'public.produtos_catalogo'::regclass
            ) THEN
                ALTER TABLE produtos_catalogo
                    ADD CONSTRAINT produtos_catalogo_pkey
                    PRIMARY KEY USING INDEX produtos_catalogo_pkey;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("ALTER TABLE produtos_catalogo DROP CONSTRAINT IF EXISTS produtos_catalogo_pkey;");
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS produtos_catalogo_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY produtos_catalogo_pkey ON produtos_catalogo (id);
            """);
    }
}

[EfDbContext(typeof(FaturamentoDbContext))]
[EfMigration("20261212010031_CreateProdutosCatalogoAtivoIndex")]
public sealed class M00031CreateProdutosCatalogoAtivoIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS ix_produtos_catalogo_ativo_id;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY ix_produtos_catalogo_ativo_id
                ON produtos_catalogo (id)
                WHERE ativo = true;
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS ix_produtos_catalogo_ativo_id;
        """);
}
