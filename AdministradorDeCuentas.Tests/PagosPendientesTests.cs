using AdministradorDeCuentas.Models.PagoEnLinea;
using AdministradorDeCuentas.Services;

namespace AdministradorDeCuentas.Tests;

public class PagosPendientesTests
{
    private static readonly DateTime Ahora = new(2026, 12, 17, 18, 0, 0, DateTimeKind.Utc);

    private static PagoPendiente Pago(string indicador, int minutosAtras, int cuenta = 201665, decimal importe = 353m) => new()
    {
        Tipo = "agua",
        Cuenta = cuenta,
        Importe = importe,
        IdOrden = $"{cuenta}_F-1",
        SessionId = "SESSION-" + indicador,
        SuccessIndicator = indicador,
        CreadoEn = Ahora.AddMinutes(-minutosAtras)
    };

    [Fact]
    public void Agregar_Conserva_Pagos_Anteriores()
    {
        var lista = PagosPendientes.Agregar(new[] { Pago("A", 5) }, Pago("B", 0), Ahora);

        Assert.NotNull(PagosPendientes.BuscarPorIndicador(lista, "A"));
        Assert.NotNull(PagosPendientes.BuscarPorIndicador(lista, "B"));
    }

    [Fact]
    public void Agregar_Descarta_Vencidos_Y_Limita_Cantidad()
    {
        var actuales = Enumerable.Range(1, 8).Select(i => Pago("P" + i, i)).Append(Pago("VIEJO", 90));

        var lista = PagosPendientes.Agregar(actuales, Pago("NUEVO", 0), Ahora);

        Assert.Equal(5, lista.Count);
        Assert.Null(PagosPendientes.BuscarPorIndicador(lista, "VIEJO"));
        Assert.Equal("NUEVO", lista[0].SuccessIndicator);
    }

    [Fact]
    public void BuscarPorIndicador_Distingue_Mayusculas_Y_Vacios()
    {
        var lista = new[] { Pago("abc", 0) };

        Assert.Null(PagosPendientes.BuscarPorIndicador(lista, "ABC"));
        Assert.Null(PagosPendientes.BuscarPorIndicador(lista, ""));
        Assert.NotNull(PagosPendientes.BuscarPorIndicador(lista, "abc"));
    }

    [Fact]
    public void BuscarReutilizable_Devuelve_Checkout_Reciente_De_La_Misma_Cuenta()
    {
        var lista = new[] { Pago("A", 3) };

        var r = PagosPendientes.BuscarReutilizable(lista, "agua", 201665, 0, "201665_F-1", 353m, Ahora);

        Assert.Equal("A", r?.SuccessIndicator);
    }

    [Theory]
    [InlineData(201666, 353, "201665_F-1", 3)]   // otra cuenta
    [InlineData(201665, 400, "201665_F-1", 3)]   // el importe cambió
    [InlineData(201665, 353, "201665_F-2", 3)]   // otra orden
    [InlineData(201665, 353, "201665_F-1", 20)]  // fuera de la ventana de reuso
    public void BuscarReutilizable_No_Reutiliza_Si_Algo_Cambia(int cuenta, decimal importe, string orden, int minutos)
    {
        var lista = new[] { Pago("A", minutos) };

        Assert.Null(PagosPendientes.BuscarReutilizable(lista, "agua", cuenta, 0, orden, importe, Ahora));
    }

    [Fact]
    public void Quitar_Elimina_Solo_El_Pago_Indicado()
    {
        var lista = PagosPendientes.Quitar(new[] { Pago("A", 1), Pago("B", 0) }, "A");

        Assert.Single(lista);
        Assert.Equal("B", lista[0].SuccessIndicator);
    }

    [Fact]
    public void Vencido_Despues_De_La_Vigencia()
    {
        Assert.False(PagosPendientes.Vencido(Pago("A", 59), Ahora));
        Assert.True(PagosPendientes.Vencido(Pago("A", 61), Ahora));
    }
}
