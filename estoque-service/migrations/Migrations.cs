using Microsoft.EntityFrameworkCore;
using Estoque.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using EfDbContext = Microsoft.EntityFrameworkCore.Infrastructure.DbContextAttribute;
using EfMigration = Microsoft.EntityFrameworkCore.Migrations.MigrationAttribute;

namespace Estoque.Migrations;

/// <summary>
/// Adapts the existing SQL-first migrations to EF Core's migration contract.
/// PostgreSQL concurrent-index commands are deliberately suppressed from the
/// transaction because PostgreSQL rejects CONCURRENTLY inside a transaction.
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000001_CreateEstoqueTables")]
public sealed class M00001CreateEstoqueTables : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE produtos (
            id UUID NOT NULL DEFAULT gen_random_uuid(),
            codigo VARCHAR(64) NOT NULL,
            descricao VARCHAR(255) NOT NULL,
            saldo INTEGER NOT NULL DEFAULT 0,
            version BIGINT NOT NULL DEFAULT 1,
            created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            deleted_at TIMESTAMPTZ NULL,
            CONSTRAINT ck_produtos_codigo_not_blank CHECK (btrim(codigo) <> ''),
            CONSTRAINT ck_produtos_descricao_not_blank CHECK (btrim(descricao) <> ''),
            CONSTRAINT ck_produtos_saldo_non_negative CHECK (saldo >= 0),
            CONSTRAINT ck_produtos_version_positive CHECK (version > 0),
            CONSTRAINT ck_produtos_deleted_at CHECK (deleted_at IS NULL OR deleted_at >= created_at)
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

        COMMENT ON COLUMN produtos.deleted_at IS
            'Soft delete: produtos removidos permanecem armazenados e nao participam dos indices de ativos.';
        COMMENT ON COLUMN produtos.version IS
            'Versao incrementada a cada atualizacao para controle de concorrencia otimista.';
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE IF EXISTS idempotency_keys;
        DROP TABLE IF EXISTS produtos;
        """);
}

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000002_CreateProdutosPkIndex")]
public sealed class M00002CreateProdutosPkIndex : Migration
{
    public override void Up()
    {
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS produtos_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY produtos_pkey ON produtos (id);
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS produtos_pkey;
        """);
}

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000003_AttachProdutosPk")]
public sealed class M00003AttachProdutosPk : Migration
{
    public override void Up() => Execute.Sql("""
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'produtos_pkey'
                  AND conrelid = 'public.produtos'::regclass
            ) THEN
                ALTER TABLE produtos
                    ADD CONSTRAINT produtos_pkey
                    PRIMARY KEY USING INDEX produtos_pkey;
            END IF;
        END
        $$;
        """);

    public override void Down()
    {
        Execute.Sql("""
            ALTER TABLE produtos DROP CONSTRAINT IF EXISTS produtos_pkey;
            """);
        Execute.Sql("DROP INDEX CONCURRENTLY IF EXISTS produtos_pkey;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY produtos_pkey ON produtos (id);
            """);
    }
}

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000004_CreateProdutosCoveringIndex")]
public sealed class M00004CreateProdutosCoveringIndex : Migration
{
    public override void Up()
    {
        Execute.Sql(
            "DROP INDEX CONCURRENTLY IF EXISTS ux_produtos_codigo_ativos_covering;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY ux_produtos_codigo_ativos_covering
                ON produtos (codigo)
                INCLUDE (id, descricao, saldo, version, created_at, updated_at)
                WHERE deleted_at IS NULL;
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS ux_produtos_codigo_ativos_covering;
        """);
}

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000005_CreateIdempotencyPkIndex")]
public sealed class M00005CreateIdempotencyPkIndex : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000006_AttachIdempotencyPk")]
public sealed class M00006AttachIdempotencyPk : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000007_CreateIdempotencyExpiryIndex")]
public sealed class M00007CreateIdempotencyExpiryIndex : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000008_CreateIdempotencyLockIndex")]
public sealed class M00008CreateIdempotencyLockIndex : Migration
{
    public override void Up()
    {
        Execute.Sql(
            "DROP INDEX CONCURRENTLY IF EXISTS idx_idempotency_keys_processing_locked_until;");
        Execute.Sql("""
            CREATE INDEX CONCURRENTLY idx_idempotency_keys_processing_locked_until
                ON idempotency_keys (locked_until)
                WHERE status = 'PROCESSING';
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS idx_idempotency_keys_processing_locked_until;
        """);
}

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000009_ConfigureRoleTimeouts")]
public sealed class M00009ConfigureRoleTimeouts : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000010_CreateIdempotencyOperationIndex")]
public sealed class M00010CreateIdempotencyOperationIndex : Migration
{
    public override void Up()
    {
        Execute.Sql(
            "DROP INDEX CONCURRENTLY IF EXISTS ux_idempotency_keys_scope_resource_active;");
        Execute.Sql("""
            CREATE UNIQUE INDEX CONCURRENTLY ux_idempotency_keys_scope_resource_active
                ON idempotency_keys (scope, resource_id)
                WHERE resource_id IS NOT NULL
                  AND status IN ('PROCESSING', 'COMPLETED');
            """);
    }

    public override void Down() => Execute.Sql("""
        DROP INDEX CONCURRENTLY IF EXISTS ux_idempotency_keys_scope_resource_active;
        """);
}

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000011_ConfigureIdleTransactionTimeout")]
public sealed class M00011ConfigureIdleTransactionTimeout : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000012_TuneStockAutovacuum")]
public sealed class M00012TuneStockAutovacuum : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE produtos SET (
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
        ALTER TABLE produtos RESET (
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20260813000013_EnablePgStatStatements")]
public sealed class M00013EnablePgStatStatements : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20261211000014_CreateMessagingOutboxInboxTables")]
public sealed class M00014CreateMessagingOutboxInboxTables : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20261211000015_CreateOutboxPkIndex")]
public sealed class M00015CreateOutboxPkIndex : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20261211000016_AttachOutboxPk")]
public sealed class M00016AttachOutboxPk : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20261211000017_CreateOutboxPendingIndex")]
public sealed class M00017CreateOutboxPendingIndex : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20261211000018_CreateInboxPkIndex")]
public sealed class M00018CreateInboxPkIndex : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20261211000019_AttachInboxPk")]
public sealed class M00019AttachInboxPk : Migration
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

[EfDbContext(typeof(EstoqueDbContext))]
[EfMigration("20261211000020_TuneMessagingAutovacuum")]
public sealed class M00020TuneMessagingAutovacuum : Migration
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
