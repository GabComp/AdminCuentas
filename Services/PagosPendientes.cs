using System.Text.Json;
using AdministradorDeCuentas.Models.PagoEnLinea;

namespace AdministradorDeCuentas.Services
{
    /// <summary>
    /// Pagos iniciados en EVO que aún no regresan, guardados en la sesión.
    ///
    /// Antes había un solo "PagoPendiente": si el ciudadano abría dos pestañas, el
    /// segundo pago reemplazaba al primero y, al pagar en la primera, EVO cobraba
    /// pero el portal no reconocía el retorno ni aplicaba el pago (y la cuenta
    /// seguía con adeudo, lista para cobrarse otra vez). Ahora se guardan varios,
    /// se identifican por su successIndicator y un checkout reciente de la misma
    /// cuenta e importe se reutiliza en lugar de abrir otro.
    /// </summary>
    public static class PagosPendientes
    {
        public const string ClaveSesion = "PagosPendientes";

        // Clave anterior (un solo pago); se lee para no perder pagos en curso al publicar.
        private const string ClaveAnterior = "PagoPendiente";

        /// <summary>Tiempo máximo para aceptar el retorno de EVO.</summary>
        public static readonly TimeSpan Vigencia = TimeSpan.FromMinutes(60);

        /// <summary>
        /// Tiempo durante el cual se reutiliza el checkout de la misma cuenta e importe.
        /// Es menor que la vigencia de la sesión de EVO para no entregar una sesión vencida.
        /// </summary>
        public static readonly TimeSpan VentanaReuso = TimeSpan.FromMinutes(15);

        private const int Maximo = 5;

        // ---- Lógica pura (probada en AdministradorDeCuentas.Tests) ----------------

        public static List<PagoPendiente> Agregar(
            IEnumerable<PagoPendiente> actuales,
            PagoPendiente nuevo,
            DateTime ahoraUtc)
        {
            return Vigentes(actuales, ahoraUtc)
                .Where(p => !string.Equals(p.SuccessIndicator, nuevo.SuccessIndicator, StringComparison.Ordinal))
                .Append(nuevo)
                .OrderByDescending(p => Utc(p.CreadoEn))
                .Take(Maximo)
                .ToList();
        }

        public static PagoPendiente? BuscarPorIndicador(
            IEnumerable<PagoPendiente> actuales,
            string? successIndicator)
        {
            if (string.IsNullOrWhiteSpace(successIndicator))
            {
                return null;
            }

            return actuales.FirstOrDefault(p =>
                string.Equals(p.SuccessIndicator, successIndicator, StringComparison.Ordinal));
        }

        /// <summary>
        /// Checkout reciente que puede reutilizarse: mismo tipo, cuenta, constancia,
        /// orden e importe, creado hace menos de <see cref="VentanaReuso"/>.
        /// </summary>
        public static PagoPendiente? BuscarReutilizable(
            IEnumerable<PagoPendiente> actuales,
            string tipo,
            int cuenta,
            long idConstancia,
            string idOrden,
            decimal importe,
            DateTime ahoraUtc)
        {
            return actuales
                .Where(p =>
                    string.Equals(p.Tipo, tipo, StringComparison.OrdinalIgnoreCase) &&
                    p.Cuenta == cuenta &&
                    p.IdConstancia == idConstancia &&
                    p.Importe == importe &&
                    !string.IsNullOrWhiteSpace(p.SessionId) &&
                    (string.IsNullOrWhiteSpace(idOrden) ||
                     string.Equals(p.IdOrden, idOrden, StringComparison.Ordinal)) &&
                    ahoraUtc - Utc(p.CreadoEn) < VentanaReuso)
                .OrderByDescending(p => Utc(p.CreadoEn))
                .FirstOrDefault();
        }

        public static List<PagoPendiente> Quitar(
            IEnumerable<PagoPendiente> actuales,
            string successIndicator)
        {
            return actuales
                .Where(p => !string.Equals(p.SuccessIndicator, successIndicator, StringComparison.Ordinal))
                .ToList();
        }

        public static bool Vencido(PagoPendiente pendiente, DateTime ahoraUtc)
        {
            var creado = Utc(pendiente.CreadoEn);
            return creado != default && ahoraUtc - creado > Vigencia;
        }

        private static IEnumerable<PagoPendiente> Vigentes(IEnumerable<PagoPendiente> actuales, DateTime ahoraUtc) =>
            actuales.Where(p => !Vencido(p, ahoraUtc));

        private static DateTime Utc(DateTime fecha) =>
            fecha.Kind == DateTimeKind.Utc ? fecha : fecha.ToUniversalTime();

        // ---- Sesión ----------------------------------------------------------------------

        public static List<PagoPendiente> Leer(ISession session)
        {
            var lista = new List<PagoPendiente>();

            var json = session.GetString(ClaveSesion);
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    lista = JsonSerializer.Deserialize<List<PagoPendiente>>(json) ?? new List<PagoPendiente>();
                }
                catch (JsonException)
                {
                    lista = new List<PagoPendiente>();
                }
            }

            var anterior = session.GetString(ClaveAnterior);
            if (!string.IsNullOrWhiteSpace(anterior))
            {
                try
                {
                    var unico = JsonSerializer.Deserialize<PagoPendiente>(anterior);
                    if (unico is not null && BuscarPorIndicador(lista, unico.SuccessIndicator) is null)
                    {
                        lista.Add(unico);
                    }
                }
                catch (JsonException)
                {
                    // Se descarta un valor ilegible.
                }
            }

            return lista;
        }

        public static void Guardar(ISession session, List<PagoPendiente> lista)
        {
            session.Remove(ClaveAnterior);

            if (lista.Count == 0)
            {
                session.Remove(ClaveSesion);
                return;
            }

            session.SetString(ClaveSesion, JsonSerializer.Serialize(lista));
        }

        public static void Registrar(ISession session, PagoPendiente nuevo) =>
            Guardar(session, Agregar(Leer(session), nuevo, DateTime.UtcNow));

        public static void Eliminar(ISession session, string successIndicator) =>
            Guardar(session, Quitar(Leer(session), successIndicator));
    }
}
