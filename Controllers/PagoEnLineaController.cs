using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using AdministradorDeCuentas.Filters;
using AdministradorDeCuentas.Models.Constancias;
using AdministradorDeCuentas.Models.PagoEnLinea;
using AdministradorDeCuentas.Services;

namespace AdministradorDeCuentas.Controllers
{
    [ApiController]
    [Route("api/pago")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public class PagoEnLineaController : ControllerBase
    {
        private readonly RecibosApiService _recibos;
        private readonly EvoPaymentService _evo;
        private readonly IConfiguration _configuration;
        private readonly ILogger<PagoEnLineaController> _logger;

        public PagoEnLineaController(
            RecibosApiService recibos,
            EvoPaymentService evo,
            IConfiguration configuration,
            ILogger<PagoEnLineaController> logger)
        {
            _recibos = recibos;
            _evo = evo;
            _configuration = configuration;
            _logger = logger;
        }

        public sealed class ConsultaAdeudoRequest
        {
            public int Cuenta { get; set; }
        }

        public sealed class IniciarPagoConstanciaRequest
        {
            public long IdConstancia { get; set; }
            public int IdCuenta { get; set; }
        }

        public sealed class ConsultaAdeudoResponse
        {
            public bool Exito { get; set; }
            public bool CuentaValida { get; set; }
            public string Nombre { get; set; } = string.Empty;
            public decimal Adeudo { get; set; }
            public bool TieneNegociacion { get; set; }
            public bool PagoEnProceso { get; set; }
            public string Mensaje { get; set; } = string.Empty;
        }

        private const string MensajePagoEnProceso =
            "Ya hay un pago en línea de esta cuenta que se está aplicando. " +
            "No vuelvas a pagar; si tienes dudas comunícate al (834) 318 72 00.";

        [HttpPost("obtener-adeudo")]
        [EnableRateLimiting("consulta-adeudo")]
        public async Task<IActionResult> ObtenerAdeudo(
            [FromBody] ConsultaAdeudoRequest? request,
            CancellationToken cancellationToken)
        {
            if (request is null || request.Cuenta <= 0 || request.Cuenta > 999999)
            {
                return BadRequest(new
                {
                    exito = false,
                    mensaje = "Ingresa un número de cuenta válido (máximo 6 dígitos)."
                });
            }

            var adeudo = await _recibos.ObtenerAdeudoAsync(request.Cuenta, cancellationToken);

            if (!adeudo.Exito)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    exito = false,
                    mensaje = adeudo.Mensaje
                });
            }

            return Ok(new ConsultaAdeudoResponse
            {
                Exito = true,
                CuentaValida = adeudo.CuentaValida,
                // La consulta pública solo muestra el nombre enmascarado.
                // El nombre completo se conserva del lado servidor para el comprobante.
                Nombre = EnmascararNombre(adeudo.Nombre),
                Adeudo = adeudo.Adeudo,
                TieneNegociacion = adeudo.TieneNegociacion,
                PagoEnProceso = adeudo.PagoEnProceso,
                Mensaje = adeudo.PagoEnProceso ? MensajePagoEnProceso : adeudo.Mensaje
            });
        }

        private static string EnmascararNombre(string? nombre)
        {
            if (string.IsNullOrWhiteSpace(nombre))
            {
                return string.Empty;
            }

            var partes = nombre.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            return string.Join(' ', partes.Select(parte =>
                parte.Length <= 1
                    ? parte
                    : $"{parte[0]}{new string('*', Math.Min(parte.Length - 1, 6))}"));
        }

        [HttpPost("iniciar")]
        [EnableRateLimiting("iniciar-pago")]
        public async Task<IActionResult> IniciarPago(
            [FromBody] IniciarPagoRequest? request,
            CancellationToken cancellationToken)
        {
            if (request is null || request.Cuenta <= 0 || request.Cuenta > 999999)
            {
                return BadRequest(new
                {
                    exito = false,
                    mensaje = "Ingresa un número de cuenta válido (máximo 6 dígitos)."
                });
            }

            var estadoPago = await _recibos.ObtenerEstadoAsync(cancellationToken);
            var pagoHabilitadoLocal = _configuration.GetValue<bool>("ApiSettings:PermitirAplicarPago");

            // No se abre el checkout si el ambiente no está autorizado para aplicar pagos
            // o si el servicio está suspendido en la configuración operativa.
            if (!pagoHabilitadoLocal || estadoPago.Suspendido)
            {
                var mensaje = !pagoHabilitadoLocal
                    ? "La aplicación de pagos está deshabilitada en este ambiente."
                    : (string.IsNullOrWhiteSpace(estadoPago.Mensaje)
                        ? "Por favor intente más tarde."
                        : estadoPago.Mensaje);

                _logger.LogWarning(
                    "Se bloqueó el inicio de pago para la cuenta {Cuenta}: {Motivo}",
                    request.Cuenta,
                    mensaje);

                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    exito = false,
                    mensaje
                });
            }

            // Se vuelve a consultar el adeudo en el servidor: nunca se confía en el importe del navegador.
            var adeudo = await _recibos.ObtenerAdeudoAsync(request.Cuenta, cancellationToken);

            if (!adeudo.Exito)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    exito = false,
                    mensaje = adeudo.Mensaje
                });
            }

            if (!adeudo.CuentaValida || adeudo.TieneNegociacion || adeudo.Adeudo <= 0)
            {
                return BadRequest(new
                {
                    exito = false,
                    mensaje = adeudo.Mensaje
                });
            }

            // La cuenta ya tiene un cobro de EVO sin aplicar: abrir otro checkout
            // podría cobrar dos veces el mismo adeudo.
            if (adeudo.PagoEnProceso)
            {
                _logger.LogWarning(
                    "Se bloqueó el inicio de pago para la cuenta {Cuenta}: ya tiene un pago en proceso.",
                    request.Cuenta);

                return Conflict(new
                {
                    exito = false,
                    mensaje = MensajePagoEnProceso
                });
            }

            var scriptUrl = _configuration["Evo:CheckoutScriptUrl"];

            if (string.IsNullOrWhiteSpace(scriptUrl))
            {
                _logger.LogError("La configuración 'Evo:CheckoutScriptUrl' no está definida.");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    exito = false,
                    mensaje = "La pasarela de pago no está configurada en este momento."
                });
            }

            // Si en esta sesión ya hay un checkout reciente de la misma cuenta e importe
            // (por ejemplo, otra pestaña), se entrega el mismo en lugar de abrir otro:
            // dos checkouts del mismo adeudo permiten cobrarlo dos veces.
            var reutilizable = PagosPendientes.BuscarReutilizable(
                PagosPendientes.Leer(HttpContext.Session),
                "agua",
                request.Cuenta,
                0,
                adeudo.IdOrdenCompra ?? string.Empty,
                adeudo.Adeudo,
                DateTime.UtcNow);

            if (reutilizable is not null)
            {
                _logger.LogInformation(
                    "Se reutiliza el checkout de la orden {Orden} para la cuenta {Cuenta}.",
                    reutilizable.IdOrden,
                    request.Cuenta);

                return Ok(new
                {
                    exito = true,
                    sessionId = reutilizable.SessionId,
                    scriptUrl,
                    idOrden = reutilizable.IdOrden,
                    importe = reutilizable.Importe,
                    nombre = EnmascararNombre(reutilizable.Nombre),
                    reutilizado = true
                });
            }

            // El sistema comercial entrega id_ordencompra; se usa como referencia de la orden EVO
            // y como cOrdenCompra en AplicarPago. Si no viene, se genera una referencia de respaldo.
            var idOrden = !string.IsNullOrWhiteSpace(adeudo.IdOrdenCompra)
                ? adeudo.IdOrdenCompra
                : $"WEB{DateTime.UtcNow:yyyyMMddHHmmss}{Random.Shared.Next(1000, 9999)}";

            // Si no se configuraron URLs absolutas, se usa la URL pública del portal
            // y, como último recurso, el host de la petición.
            var basePublica = _configuration["Portal:PublicBaseUrl"]?.TrimEnd('/');

            var returnUrl = _configuration["Evo:ReturnUrl"]?.Trim();
            if (string.IsNullOrWhiteSpace(returnUrl))
            {
                returnUrl = !string.IsNullOrWhiteSpace(basePublica)
                    ? $"{basePublica}/pago-en-linea/retorno"
                    : $"{Request.Scheme}://{Request.Host}/pago-en-linea/retorno";
            }

            var cancelUrl = _configuration["Evo:CancelUrl"]?.Trim();
            if (string.IsNullOrWhiteSpace(cancelUrl))
            {
                cancelUrl = !string.IsNullOrWhiteSpace(basePublica)
                    ? $"{basePublica}/pago-en-linea"
                    : $"{Request.Scheme}://{Request.Host}/pago-en-linea";
            }

            try
            {
                var sesion = await _evo.IniciarCheckoutAsync(
                    idOrden,
                    adeudo.Adeudo,
                    returnUrl,
                    cancelUrl,
                    cancellationToken);

                var pendiente = new PagoPendiente
                {
                    Cuenta = request.Cuenta,
                    Nombre = adeudo.Nombre,
                    Importe = adeudo.Adeudo,
                    IdOrden = idOrden,
                    IdSaldo = adeudo.IdSaldo,
                    Servidor = string.IsNullOrWhiteSpace(adeudo.Servidor)
                        ? estadoPago.Servidor
                        : adeudo.Servidor,
                    SessionId = sesion.Session!.Id!,
                    SessionVersion = sesion.Session.Version ?? string.Empty,
                    SuccessIndicator = sesion.SuccessIndicator ?? string.Empty,
                    CreadoEn = DateTime.UtcNow
                };

                var registro = await _recibos.RegistrarIntentoAsync(
                    new RegistrarIntentoRequest
                    {
                        NCuenta = pendiente.Cuenta,
                        IdSaldo = pendiente.IdSaldo > 0 ? pendiente.IdSaldo : null,
                        COrdenCompra = pendiente.IdOrden,
                        DImporte = pendiente.Importe,
                        SuccessIndicator = pendiente.SuccessIndicator,
                        CSessionId = pendiente.SessionId,
                        CSessionVersion = pendiente.SessionVersion,
                        Servidor = pendiente.Servidor
                    },
                    cancellationToken);

                // Sin intento registrado no se abre el checkout, en ningún modo:
                // la API responde 409 si la cuenta ya tiene un cobro sin aplicar y
                // 503 si no pudo guardar el intento; un cobro sin registro no
                // aparecería en la conciliación (vw_PagoLinea_PorRevisar).
                // La sesión de EVO ya creada expira sola sin cobrar.
                if (!registro.Exito)
                {
                    _logger.LogWarning(
                        "No se pudo registrar el intento de pago para la cuenta {Cuenta} ({Servidor}): {Mensaje}",
                        request.Cuenta,
                        pendiente.Servidor,
                        registro.Mensaje);

                    return StatusCode(
                        registro.Conflicto
                            ? StatusCodes.Status409Conflict
                            : StatusCodes.Status502BadGateway,
                        new
                        {
                            exito = false,
                            mensaje = registro.Conflicto
                                ? MensajePagoEnProceso
                                : registro.Mensaje
                        });
                }

                PagosPendientes.Registrar(HttpContext.Session, pendiente);

                HttpContext.Session.Remove("PagoCompletado");

                return Ok(new
                {
                    exito = true,
                    sessionId = pendiente.SessionId,
                    scriptUrl,
                    idOrden,
                    importe = pendiente.Importe,
                    nombre = EnmascararNombre(pendiente.Nombre)
                });
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogError(ex, "Configuración incompleta de la pasarela de pago.");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    exito = false,
                    mensaje = "La pasarela de pago no está configurada correctamente."
                });
            }
            catch (EvoPaymentException ex)
            {
                _logger.LogWarning(ex, "No se pudo iniciar la sesión de EVO para la orden {Orden}.", idOrden);
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    exito = false,
                    mensaje = ex.Message
                });
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Tiempo de espera agotado al iniciar EVO para la orden {Orden}.", idOrden);
                return StatusCode(StatusCodes.Status504GatewayTimeout, new
                {
                    exito = false,
                    mensaje = "La pasarela de pago tardó demasiado. Intenta de nuevo."
                });
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Error de comunicación con EVO al iniciar la orden {Orden}.", idOrden);
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    exito = false,
                    mensaje = "No fue posible conectar con la pasarela de pago."
                });
            }
        }

        [HttpPost("constancia/iniciar")]
        [ValidarSesion]
        [EnableRateLimiting("constancias")]
        public async Task<IActionResult> IniciarPagoConstancia(
            [FromBody] IniciarPagoConstanciaRequest? request,
            CancellationToken cancellationToken)
        {
            if (request is null || request.IdConstancia <= 0 || request.IdCuenta <= 0)
            {
                return BadRequest(new { exito = false, mensaje = "Solicitud de pago inválida." });
            }

            if (!CuentaPerteneceAlUsuario(request.IdCuenta))
            {
                _logger.LogWarning(
                    "El usuario intentó pagar una constancia de una cuenta ajena ({Cuenta}).",
                    request.IdCuenta);

                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    exito = false,
                    mensaje = "No tienes acceso a esa cuenta."
                });
            }

            var preview = await _recibos.ObtenerPreviewPagoConstanciaAsync(
                request.IdConstancia,
                request.IdCuenta,
                cancellationToken);

            if (!preview.Exito)
            {
                return BadRequest(new { exito = false, mensaje = preview.Mensaje });
            }

            if (!preview.PuedeCobrar)
            {
                return BadRequest(new
                {
                    exito = false,
                    mensaje = string.IsNullOrWhiteSpace(preview.Mensaje)
                        ? "La constancia no se encuentra disponible para pago."
                        : preview.Mensaje
                });
            }

            var scriptUrl = _configuration["Evo:CheckoutScriptUrl"];

            if (string.IsNullOrWhiteSpace(scriptUrl))
            {
                _logger.LogError("La configuración 'Evo:CheckoutScriptUrl' no está definida.");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    exito = false,
                    mensaje = "La pasarela de pago no está configurada en este momento."
                });
            }

            var basePublica = _configuration["Portal:PublicBaseUrl"]?.TrimEnd('/');
            var returnUrl = _configuration["Evo:ReturnUrl"]?.Trim();

            if (string.IsNullOrWhiteSpace(returnUrl))
            {
                returnUrl = !string.IsNullOrWhiteSpace(basePublica)
                    ? $"{basePublica}/pago-en-linea/retorno"
                    : $"{Request.Scheme}://{Request.Host}/pago-en-linea/retorno";
            }

            var cancelUrl = _configuration["Evo:CancelUrl"]?.Trim();

            if (string.IsNullOrWhiteSpace(cancelUrl))
            {
                cancelUrl = !string.IsNullOrWhiteSpace(basePublica)
                    ? $"{basePublica}/pago-en-linea"
                    : $"{Request.Scheme}://{Request.Host}/pago-en-linea";
            }

            // Mismo criterio que en el pago de recibos: no abrir un segundo checkout
            // de la misma constancia desde esta sesión.
            var reutilizable = PagosPendientes.BuscarReutilizable(
                PagosPendientes.Leer(HttpContext.Session),
                "constancia",
                preview.IdCuenta,
                preview.IdConstancia,
                string.Empty,
                preview.Total,
                DateTime.UtcNow);

            if (reutilizable is not null)
            {
                return Ok(new
                {
                    exito = true,
                    sessionId = reutilizable.SessionId,
                    scriptUrl,
                    idOrden = reutilizable.IdOrden,
                    importe = reutilizable.Importe,
                    nombre = reutilizable.Nombre,
                    folioConstancia = reutilizable.FolioConstancia,
                    reutilizado = true
                });
            }

            var idOrden = $"C{request.IdConstancia}-{Guid.NewGuid().ToString("N")[..16]}";

            try
            {
                var sesion = await _evo.IniciarCheckoutAsync(
                    idOrden,
                    preview.Total,
                    returnUrl,
                    cancelUrl,
                    cancellationToken,
                    "Pago de constancia de no adeudo",
                    $"Constancia-{preview.Folio}");

                var pendiente = new PagoPendiente
                {
                    Tipo = "constancia",
                    Cuenta = preview.IdCuenta,
                    Nombre = preview.Nombre,
                    Importe = preview.Total,
                    IdOrden = idOrden,
                    IdConstancia = preview.IdConstancia,
                    FolioConstancia = preview.Folio,
                    Servidor = "comapa",
                    SessionId = sesion.Session!.Id!,
                    SessionVersion = sesion.Session.Version ?? string.Empty,
                    SuccessIndicator = sesion.SuccessIndicator ?? string.Empty,
                    CreadoEn = DateTime.UtcNow
                };

                PagosPendientes.Registrar(HttpContext.Session, pendiente);

                HttpContext.Session.Remove("PagoCompletado");

                return Ok(new
                {
                    exito = true,
                    sessionId = pendiente.SessionId,
                    scriptUrl,
                    idOrden,
                    importe = pendiente.Importe,
                    nombre = pendiente.Nombre,
                    folioConstancia = pendiente.FolioConstancia
                });
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogError(ex, "Configuración incompleta de la pasarela de pago.");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    exito = false,
                    mensaje = "La pasarela de pago no está configurada correctamente."
                });
            }
            catch (EvoPaymentException ex)
            {
                _logger.LogWarning(ex, "No se pudo iniciar EVO para la constancia {Constancia}.", request.IdConstancia);
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    exito = false,
                    mensaje = ex.Message
                });
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Tiempo de espera agotado al iniciar EVO para la constancia {Constancia}.",
                    request.IdConstancia);

                return StatusCode(StatusCodes.Status504GatewayTimeout, new
                {
                    exito = false,
                    mensaje = "La pasarela de pago tardó demasiado. Intenta de nuevo."
                });
            }
        }

        private bool CuentaPerteneceAlUsuario(int idCuenta)
        {
            var cuentasJson = HttpContext.Session.GetString("CuentasUsuario");

            if (string.IsNullOrWhiteSpace(cuentasJson))
            {
                return false;
            }

            try
            {
                var cuentas = JsonSerializer.Deserialize<List<CuentaSesionItem>>(
                    cuentasJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                return cuentas?.Any(c => c.CUENTA_COMAPA == idCuenta) == true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private sealed class CuentaSesionItem
        {
            public int CUENTA_COMAPA { get; set; }
        }
    }
}
