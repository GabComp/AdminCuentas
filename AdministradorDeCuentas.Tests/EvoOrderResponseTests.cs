using System.Text.Json;
using AdministradorDeCuentas.Models.PagoEnLinea;

namespace AdministradorDeCuentas.Tests;

public class EvoOrderResponseTests
{
    [Fact]
    public void Deserializa_Estado_Y_Transacciones_De_Evo()
    {
        const string json = """
        {
          "result": "SUCCESS",
          "status": "CAPTURED",
          "id": "C472194059",
          "currency": "MXN",
          "amount": 204.13,
          "merchantAmount": 204.13,
          "transaction": [
            { "transaction": { "type": "AUTHENTICATION" }, "result": "SUCCESS" },
            { "transaction": { "type": "PAYMENT" }, "result": "SUCCESS" }
          ]
        }
        """;

        var orden = JsonSerializer.Deserialize<EvoOrderResponse>(json);

        Assert.NotNull(orden);
        Assert.Equal("SUCCESS", orden!.Result);
        Assert.Equal("CAPTURED", orden.Status);
        Assert.Equal("MXN", orden.Currency);
        Assert.Equal(204.13m, orden.Amount);
        Assert.NotNull(orden.Transactions);
        Assert.Equal(2, orden.Transactions!.Count);
        Assert.Contains(orden.Transactions, t =>
            t.Result == "SUCCESS" && t.Transaction?.Type == "PAYMENT");
    }
}
