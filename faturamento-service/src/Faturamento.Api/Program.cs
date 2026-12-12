using Faturamento.Api.Extensions;

if (args is ["--healthcheck"])
{
    return await ExecutarHealthCheckContainerAsync().ConfigureAwait(false);
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ConfigurarLogsEstruturados();
builder.Services
    .AdicionarPersistenciaEMensageria(builder.Configuration, builder.Environment)
    .AdicionarSegurancaECors(builder.Configuration, builder.Environment)
    .AdicionarObservabilidade(builder.Configuration);

var app = builder.Build();
app.ConfigurarPipelineHttp();
app.Run();

return 0;

static async Task<int> ExecutarHealthCheckContainerAsync()
{
    try
    {
        using var cliente = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        using var resposta = await cliente.GetAsync(
            "http://127.0.0.1:8080/health",
            HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        return resposta.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception excecao) when (excecao is HttpRequestException or TaskCanceledException)
    {
        return 1;
    }
}

public partial class Program;
