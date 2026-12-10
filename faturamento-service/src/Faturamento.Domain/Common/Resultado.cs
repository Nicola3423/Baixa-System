namespace Faturamento.Domain.Common;

public readonly record struct Resultado
{
    private Resultado(bool ehSucesso, Erro erro)
    {
        EhSucesso = ehSucesso;
        Erro = erro;
    }

    public bool EhSucesso { get; }

    public bool EhFalha => !EhSucesso;

    public Erro Erro { get; }

    public static Resultado Sucesso() => new(true, Erro.Nenhum);

    public static Resultado Falha(Erro erro) => new(false, erro);
}

public readonly record struct Resultado<T>
{
    private Resultado(bool ehSucesso, T? valor, Erro erro)
    {
        EhSucesso = ehSucesso;
        Valor = valor;
        Erro = erro;
    }

    public bool EhSucesso { get; }

    public bool EhFalha => !EhSucesso;

    public T? Valor { get; }

    public Erro Erro { get; }

    public static Resultado<T> Sucesso(T valor) => new(true, valor, Erro.Nenhum);

    public static Resultado<T> Falha(Erro erro) => new(false, default, erro);
}
