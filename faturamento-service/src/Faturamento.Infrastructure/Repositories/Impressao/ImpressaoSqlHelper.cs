using System.Text.Json;
using Faturamento.Domain.Common;
using Faturamento.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

internal static class ImpressaoSqlHelper
{
    public const string StatusProcessando = "PROCESSING";
    public const string StatusConcluido = "COMPLETED";
    public const string StatusFalha = "FAILED";
    public const string NomeConsumidorResultado = "faturamento.baixa-resultado";
    public static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    public static NpgsqlCommand CriarComando(
        string sql,
        NpgsqlConnection conexao,
        NpgsqlTransaction? transacao = null) =>
        new(sql, conexao, transacao)
        {
            CommandTimeout = PostgresErrorTranslator.TempoLimiteConsultaSegundos,
        };

    public static void AdicionarParametro(NpgsqlCommand comando, NpgsqlDbType tipo, object valor)
    {
        var parametro = comando.CreateParameter();
        parametro.NpgsqlDbType = tipo;
        parametro.Value = valor;
        comando.Parameters.Add(parametro);
    }

    public static short ObterStatusResposta(TipoErro tipo) => tipo switch
    {
        TipoErro.Validacao => 400,
        TipoErro.NaoEncontrado => 404,
        TipoErro.Conflito => 409,
        TipoErro.SaldoInsuficiente => 422,
        TipoErro.DependenciaIndisponivel or TipoErro.TempoLimiteDependencia => 503,
        TipoErro.Cancelado => 408,
        _ => 500,
    };
}
