using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using PrototipoComapa.Extensions;
using PrototipoComapa.Utilerias;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static PrototipoComapa.Models.API.Transactions.UsuarioWebTransactions;
using static PrototipoComapa.Models.UsuarioWeb.UsuarioWebModel;

namespace PrototipoComapa.Controllers
{
    public class LoginController : Controller
    {
        private const string PrefijoOtpRegistro = "otp-registro:";
        private const int OtpTtlMinutos = 10;
        private const int OtpMaxIntentos = 5;

        private const string PrefijoLoginBloqueo = "login-bloqueo:";
        private const int LoginMaxIntentos = 5;
        private const int LoginBloqueoMinutos = 15;

        private sealed record OtpRegistro(string Codigo, DateTime Expira, int Intentos);
        private sealed record IntentosLogin(int Intentos, DateTime BloqueadoHasta);

        private readonly HttpClient _ApiClient;
        private readonly IConfiguration _configuration;
        //private string ENDPOINT_API = "https://financiero.comapavictoria.gob.mx/";
        //private string ENDPOINT_API = "http://192.168.1.70:62863/api";
        private readonly ILogger<LoginController> _logger;
        private readonly EmailService _emailService;
        private readonly IMemoryCache _cache;
        private readonly IHostEnvironment _entorno;

        public LoginController(
            ILogger<LoginController> logger,
            IHttpClientFactory factory,
            IConfiguration configuration,
            EmailService emailService,
            IMemoryCache cache,
            IHostEnvironment entorno)
        {
            _logger = logger;
            _configuration = configuration;
            _emailService = emailService;
            _cache = cache;
            _entorno = entorno;
            _ApiClient = factory.CreateClient("ApiGeneralClient");
        }

        [HttpPost]
        [EnableRateLimiting("login")]
        public async Task<JsonResult> InicioSesion([FromBody] UsuarioWebRegistroRequest? request)
        {
            // La pantalla acepta usuario o correo: el script manda el correo en
            // CORREO_ELECTRONICO y deja USUARIO vacío.
            var identificador = !string.IsNullOrWhiteSpace(request?.USUARIO)
                ? request!.USUARIO.Trim()
                : request?.CORREO_ELECTRONICO?.Trim() ?? string.Empty;

            if (request is null ||
                string.IsNullOrWhiteSpace(identificador) ||
                identificador.Length > 254 ||
                string.IsNullOrWhiteSpace(request.CONTRASENIA))
            {
                return ErrorGenerico("Usuario y contraseña son requeridos.");
            }

            var esCorreo = identificador.Contains('@');

            try
            {
                var claveBloqueo = ObtenerClaveBloqueo(identificador);

                if (EstaBloqueado(claveBloqueo))
                {
                    _logger.LogWarning(
                        "Inicio de sesión bloqueado para {Usuario} desde {IP}.",
                        identificador, ClienteIp());

                    return ErrorGenerico("Demasiados intentos fallidos. Espera unos minutos e inténtalo de nuevo.");
                }

                var apiRequest = new ApiRequest
                {
                    Application = "LoginServicios",
                    TransactionList = new List<TransactionRequest>
                    {
                        new TransactionRequest
                        {
                            TransactionName = "UsuarioWeb",
                            TransactionError = "",
                            TransactionLog = true,
                            TransactionAttributes = new UsuarioWebRegistroRequest
                            {
                                // El cliente no decide la acción: este endpoint solo autentica.
                                ACCION = "ACCE",
                                // El SP busca por usuario o por correo; solo se envía el que corresponde.
                                USUARIO = esCorreo ? string.Empty : identificador,
                                CONTRASENIA = request.CONTRASENIA,
                                CORREO_ELECTRONICO = esCorreo ? identificador : string.Empty
                            }
                        }
                    }
                };

                var json = JsonSerializer.Serialize(apiRequest);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _ApiClient.PostAsync("API/Transaction", content);
                var responseContent = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "La API de login respondió {StatusCode} al autenticar.",
                        (int)response.StatusCode);

                    return ErrorGenerico("No fue posible iniciar sesión en este momento. Intenta de nuevo.");
                }

                var apiResponse = JsonSerializer.Deserialize<ApiResponse>(responseContent);

                if (apiResponse is null)
                {
                    _logger.LogWarning("La API de login devolvió una respuesta vacía o inválida.");
                    return ErrorGenerico("No fue posible iniciar sesión en este momento. Intenta de nuevo.");
                }

                if (apiResponse.ResponseCode != 1)
                {
                    _logger.LogWarning(
                        "La API de login rechazó la solicitud: {Mensaje}.",
                        apiResponse.ResponseMessage);

                    return CredencialesInvalidas(claveBloqueo);
                }

                if (apiResponse.TransactionResponses is null || apiResponse.TransactionResponses.Count == 0)
                {
                    return CredencialesInvalidas(claveBloqueo);
                }

                var transaction = apiResponse.TransactionResponses[0];

                // La sesión se crea únicamente cuando el backend confirmó el acceso.
                if (transaction.TransactionStatus != 1)
                {
                    _logger.LogWarning(
                        "Inicio de sesión rechazado: {Mensaje}.",
                        transaction.TransactionMessage);

                    return CredencialesInvalidas(claveBloqueo);
                }

                var usuarioSesion = transaction.TransactionResults?.FirstOrDefault();

                if (usuarioSesion is null)
                {
                    _logger.LogWarning("El login fue exitoso pero no devolvió datos de usuario.");
                    return ErrorGenerico("No fue posible iniciar sesión en este momento. Intenta de nuevo.");
                }

                var idUsuario = usuarioSesion.mensaje ?? string.Empty;

                // Credenciales inválidas detectadas en el backend (usuario o
                // contraseña incorrectos). Se cuenta para el bloqueo temporal.
                if (string.Equals(
                        idUsuario,
                        "USUARIO O CONTRASEÑA INVALIDOS",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return CredencialesInvalidas(claveBloqueo);
                }

                if (!int.TryParse(idUsuario, out var idUsuarioNumerico) || idUsuarioNumerico <= 0)
                {
                    _logger.LogWarning("El login devolvió un ID_USUARIO no válido.");
                    return ErrorGenerico("No fue posible iniciar sesión en este momento. Intenta de nuevo.");
                }

                // Se limpia cualquier estado previo antes de crear la sesión autenticada.
                HttpContext.Session.Clear();
                HttpContext.Session.SetString("UsuarioSesion", JsonSerializer.Serialize(usuarioSesion));
                HttpContext.Session.SetString("ID_USUARIO", idUsuarioNumerico.ToString());

                _cache.Remove(claveBloqueo);

                return Json(new UsuarioWebRegistroResponse
                {
                    Exito = true,
                    Datos = transaction.TransactionResults ?? new List<objReponse>(),
                    Mensaje = "Consulta exitosa"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error inesperado al iniciar sesión.");
                return ErrorGenerico("No fue posible iniciar sesión en este momento. Intenta de nuevo.");
            }
        }

        private static JsonResult ErrorGenerico(string mensaje) =>
            new(new UsuarioWebRegistroResponse
            {
                Exito = false,
                Mensaje = mensaje,
                Url = ""
            });

        private static JsonResult RestablecimientoGenerico() =>
            new(new
            {
                exito = true,
                mensaje = "Si el correo está registrado, recibirás instrucciones para restablecer tu contraseña."
            });

        // Este método atiende registro (ALTA), actualización de datos (ACT) y
        // cambio de contraseña con la temporal (CONTRA). La baja de usuarios no
        // se expone: el portal no la usa.
        [HttpPost]
        [EnableRateLimiting("registro")]
        public async Task<JsonResult> UsuarioWeb([FromBody] UsuarioWebRegistroRequest? request)
        {
            if (request is null)
            {
                return ErrorGenerico("Solicitud inválida.");
            }

            var accion = (request.ACCION ?? string.Empty).Trim().ToUpperInvariant();

            if (accion is not ("ALTA" or "ACT" or "CONTRA"))
            {
                return ErrorGenerico("Acción no permitida.");
            }

            var idUsuarioSesion = HttpContext.Session.GetString("ID_USUARIO") ?? string.Empty;

            if (accion == "ACT" &&
                (!int.TryParse(idUsuarioSesion, out var idSesion) || idSesion <= 0))
            {
                return ErrorGenerico("La sesión expiró. Inicia sesión nuevamente.");
            }

            // ACT usa el ID de la sesión y nunca el del cuerpo de la petición.
            // ALTA lo asigna el backend y CONTRA identifica al usuario por
            // usuario o correo y la contraseña temporal.
            request.ID_USUARIO = accion == "ACT" ? idUsuarioSesion : string.Empty;

            try
            {
                if (accion == "CONTRA")
                {
                    var identificador = request.USUARIO?.Trim() ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(identificador) ||
                        string.IsNullOrWhiteSpace(request.CODIGO) ||
                        string.IsNullOrWhiteSpace(request.CONTRASENIA))
                    {
                        return ErrorGenerico("El usuario o correo, la contraseña temporal y la nueva contraseña son requeridos.");
                    }

                    if (!ContraseniaValida(request.CONTRASENIA))
                    {
                        return ErrorGenerico(MensajeContraseniaInvalida);
                    }

                    // La API busca por usuario o por correo.
                    request.USUARIO = identificador;
                    request.CORREO_ELECTRONICO = identificador;
                    request.CODIGO = request.CODIGO.Trim();
                }

                if (accion == "ALTA" &&
                    (string.IsNullOrWhiteSpace(request.CONTRASENIA) || !ContraseniaValida(request.CONTRASENIA)))
                {
                    return ErrorGenerico(MensajeContraseniaInvalida);
                }

                if (accion == "ACT")
                {
                    if (string.IsNullOrEmpty(request.CONTRASENIA_ACTUAL))
                    {
                        return ErrorGenerico("Escribe tu contraseña actual para confirmar los cambios.");
                    }

                    // La nueva contraseña es opcional; si viene debe cumplir la política.
                    if (!string.IsNullOrEmpty(request.CONTRASENIA) && !ContraseniaValida(request.CONTRASENIA))
                    {
                        return ErrorGenerico(MensajeContraseniaInvalida);
                    }
                }

                if (accion is "ALTA" or "ACT")
                {
                    if (string.IsNullOrWhiteSpace(request.USUARIO))
                    {
                        return ErrorGenerico("El usuario es requerido.");
                    }

                    if (string.IsNullOrWhiteSpace(request.CORREO_ELECTRONICO) ||
                        request.CORREO_ELECTRONICO.Length > 254 ||
                        !Regex.IsMatch(request.CORREO_ELECTRONICO, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                    {
                        return ErrorGenerico("El correo electrónico no tiene un formato válido.");
                    }

                    if (string.IsNullOrWhiteSpace(request.TELEFONO_CEL) ||
                        !Regex.IsMatch(request.TELEFONO_CEL, @"^\d{10}$"))
                    {
                        return ErrorGenerico("El teléfono debe contener 10 dígitos.");
                    }

                    if (request.USUARIO.Length > 100 ||
                        !Regex.IsMatch(request.USUARIO, @"^[A-Za-zÁÉÍÓÚáéíóúÑñ ]+$"))
                    {
                        return ErrorGenerico("El nombre solo debe contener letras.");
                    }
                }

                // El registro (ALTA) exige confirmar el correo con un código OTP.
                if (accion == "ALTA")
                {
                    if (string.IsNullOrWhiteSpace(request.CODIGO) ||
                        !Regex.IsMatch(request.CODIGO.Trim(), @"^\d{6}$"))
                    {
                        return ErrorGenerico("El código de verificación es requerido.");
                    }

                    var correoNormalizado = NormalizarCorreo(request.CORREO_ELECTRONICO);
                    var claveOtp = PrefijoOtpRegistro + correoNormalizado;

                    if (!_cache.TryGetValue<OtpRegistro>(claveOtp, out var otp) ||
                        otp is null ||
                        otp.Expira < DateTime.UtcNow)
                    {
                        return ErrorGenerico("El código de verificación es inválido o expiró. Solicita uno nuevo.");
                    }

                    // Agotados los intentos el código deja de servir, aunque después
                    // llegue el correcto.
                    if (otp.Intentos >= OtpMaxIntentos)
                    {
                        _cache.Remove(claveOtp);
                        return ErrorGenerico("Demasiados intentos. Solicita un nuevo código.");
                    }

                    if (!string.Equals(otp.Codigo, request.CODIGO.Trim(), StringComparison.Ordinal))
                    {
                        var nuevosIntentos = otp.Intentos + 1;

                        if (nuevosIntentos >= OtpMaxIntentos)
                        {
                            _cache.Remove(claveOtp);
                            return ErrorGenerico("Demasiados intentos. Solicita un nuevo código.");
                        }

                        // Se conserva la expiración original del código.
                        _cache.Set(claveOtp, otp with { Intentos = nuevosIntentos }, new DateTimeOffset(otp.Expira, TimeSpan.Zero));

                        return ErrorGenerico("El código de verificación es incorrecto.");
                    }

                    _cache.Remove(claveOtp);

                    // El código ya se validó; no debe viajar al backend.
                    request.CODIGO = string.Empty;
                }

                var apiRequest = new ApiRequest
                {
                    Application = "LoginServicios",
                    TransactionList = new List<TransactionRequest>
                    {
                        new TransactionRequest
                        {
                            TransactionName = "UsuarioWeb",
                            TransactionError = "",
                            TransactionLog = true,
                            TransactionAttributes = new UsuarioWebRegistroRequest
                            {
                                ACCION = accion,
                                USUARIO = request.USUARIO?.Trim() ?? string.Empty,
                                CONTRASENIA = request.CONTRASENIA ?? string.Empty,
                                CORREO_ELECTRONICO = request.CORREO_ELECTRONICO?.Trim() ?? string.Empty,
                                TELEFONO_CEL = request.TELEFONO_CEL?.Trim() ?? string.Empty,
                                MOTIVO_BAJA = request.MOTIVO_BAJA ?? string.Empty,
                                ID_USUARIO = request.ID_USUARIO,
                                CODIGO = request.CODIGO ?? string.Empty,
                                CONTRASENIA_ACTUAL = accion == "ACT"
                                    ? request.CONTRASENIA_ACTUAL ?? string.Empty
                                    : string.Empty
                            }
                        }
                    }
                };

                var json = JsonSerializer.Serialize(apiRequest);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _ApiClient.PostAsync("API/Transaction", content);
                var responseContent = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "La API de usuarios respondió {StatusCode} para la acción {Accion}.",
                        (int)response.StatusCode,
                        accion);

                    return ErrorGenerico("No fue posible completar la operación. Intenta de nuevo.");
                }

                var apiResponse = JsonSerializer.Deserialize<ApiResponse>(responseContent);

                if (apiResponse is null)
                {
                    _logger.LogWarning("La API de usuarios devolvió una respuesta vacía o inválida.");
                    return ErrorGenerico("No fue posible completar la operación. Intenta de nuevo.");
                }

                if (apiResponse.ResponseCode != 1)
                {
                    _logger.LogWarning(
                        "La API de usuarios rechazó la acción {Accion}: {Mensaje}.",
                        accion,
                        apiResponse.ResponseMessage);

                    return ErrorGenerico(
                        apiResponse.ResponseMessage ?? "No fue posible completar la operación.");
                }

                if (apiResponse.TransactionResponses is null ||
                    apiResponse.TransactionResponses.Count == 0)
                {
                    return ErrorGenerico("No fue posible completar la operación. Intenta de nuevo.");
                }

                var transaction = apiResponse.TransactionResponses[0];

                if (transaction.TransactionStatus != 1)
                {
                    _logger.LogWarning(
                        "La transacción {Accion} falló: {Mensaje}.",
                        accion,
                        transaction.TransactionMessage);

                    return ErrorGenerico(
                        transaction.TransactionMessage ?? "No fue posible completar la operación.");
                }

                var resultadoSp = transaction.TransactionResults?.FirstOrDefault()?.mensaje?.Trim() ?? string.Empty;

                if (accion is "ACT" or "CONTRA")
                {
                    if (!string.Equals(resultadoSp, "OK", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning("La acción {Accion} no se aplicó: {Resultado}.", accion, resultadoSp);

                        return ErrorGenerico(resultadoSp.ToUpperInvariant() switch
                        {
                            "CONTRASEÑA ACTUAL INCORRECTA" => "La contraseña actual es incorrecta.",
                            "CONTRASEÑA TEMPORAL INVALIDA O VENCIDA" =>
                                "Los datos no coinciden o la contraseña temporal ya venció. Solicita una nueva.",
                            "USUARIO O CORREO YA REGISTRADOS" => "Ese usuario o correo ya pertenece a otra cuenta.",
                            _ => "No fue posible completar la operación. Intenta de nuevo."
                        });
                    }

                    if (accion == "ACT")
                    {
                        // La sesión refleja los datos nuevos.
                        var usuarioSesion = HttpContext.Session.GetObject<objReponse>("UsuarioSesion");
                        if (usuarioSesion is not null)
                        {
                            usuarioSesion.NOMBRE = request.USUARIO?.Trim() ?? string.Empty;
                            usuarioSesion.CORREO = request.CORREO_ELECTRONICO?.Trim() ?? string.Empty;
                            usuarioSesion.mensaje2 = request.TELEFONO_CEL?.Trim() ?? string.Empty;
                            HttpContext.Session.SetString("UsuarioSesion", JsonSerializer.Serialize(usuarioSesion));
                        }
                    }
                }

                if (accion == "ALTA")
                {
                    var correoBienvenida = request.CORREO_ELECTRONICO?.Trim();
                    if (!string.IsNullOrWhiteSpace(correoBienvenida))
                    {
                        // El envío es informativo y no bloquea el registro.
                        _ = _emailService.SendEmailAsync(
                            correoBienvenida,
                            "Bienvenido al portal de COMAPA Victoria",
                            EmailTemplates.Bienvenida(
                                request.USUARIO?.Trim() ?? string.Empty,
                                correoBienvenida));
                    }
                }

                return Json(new UsuarioWebRegistroResponse
                {
                    Exito = true,
                    Datos = transaction.TransactionResults ?? new List<objReponse>(),
                    Mensaje = "Operación exitosa"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error inesperado en la operación {Accion}.", accion);
                return ErrorGenerico("No fue posible completar la operación. Intenta de nuevo.");
            }
        }

        [HttpPost]
        [EnableRateLimiting("registro")]
        public async Task<JsonResult> EnviarCodigoRegistro([FromBody] EnivoCorreoRequest? userRequest)
        {
            var correo = userRequest?.UserDatos?.CORREO_ELECTRONICO?.Trim();

            if (string.IsNullOrWhiteSpace(correo) ||
                correo.Length > 254 ||
                !Regex.IsMatch(correo, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
            {
                return Json(new { exito = false, mensaje = "El correo electrónico no es válido." });
            }

            var codigo = GenerarCodigoOtp();
            var claveOtp = PrefijoOtpRegistro + NormalizarCorreo(correo);
            var otp = new OtpRegistro(codigo, DateTime.UtcNow.AddMinutes(OtpTtlMinutos), 0);

            _cache.Set(claveOtp, otp, TimeSpan.FromMinutes(OtpTtlMinutos));

            var envio = await _emailService.SendEmailAsync(
                correo,
                "Código de verificación",
                EmailTemplates.CodigoVerificacion(codigo));

            if (!envio.Exito)
            {
                _logger.LogWarning(
                    "No se pudo enviar el código de verificación a {Correo}: {Mensaje}.",
                    correo,
                    envio.Mensaje);

                _cache.Remove(claveOtp);

                return Json(new
                {
                    exito = false,
                    mensaje = string.IsNullOrWhiteSpace(envio.Mensaje)
                        ? "No fue posible enviar el código de verificación. Intenta de nuevo."
                        : envio.Mensaje
                });
            }

            // En desarrollo se expone el código para poder probar el flujo sin SMTP.
            var codigoDepuracion = _entorno.IsDevelopment() ? codigo : null;

            return Json(new
            {
                exito = true,
                mensaje = "Enviamos un código de verificación a tu correo.",
                codigoDepuracion
            });
        }

        [HttpPost]
        [EnableRateLimiting("restablecimiento")]
        public async Task<JsonResult> Restablecimiento(
            [FromBody] EnivoCorreoRequest? userRequest,
            CancellationToken cancellationToken)
        {
            var user = userRequest?.UserDatos;

            if (user is null)
            {
                return Json(new { exito = false, mensaje = "Solicitud inválida." });
            }

            if (string.IsNullOrWhiteSpace(user.CORREO_ELECTRONICO) ||
                user.CORREO_ELECTRONICO.Length > 254 ||
                !Regex.IsMatch(user.CORREO_ELECTRONICO, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
            {
                return Json(new { exito = false, mensaje = "El correo electrónico no es válido." });
            }

            try
            {
                var solicitud = new UsuarioWebRegistroRequest
                {
                    ACCION = "CORR",
                    USUARIO = user.USUARIO,
                    CONTRASENIA = string.Empty,
                    CORREO_ELECTRONICO = user.CORREO_ELECTRONICO,
                    TELEFONO_CEL = user.TELEFONO_CEL,
                    MOTIVO_BAJA = user.MOTIVO_BAJA,
                    ID_USUARIO = user.ID_USUARIO,
                    CODIGO = user.CODIGO
                };

                // 1) Validar que el correo corresponda a un usuario, sin cambiar la contraseña.
                var (valido, datos, error) = await EjecutarUsuarioWebAsync(solicitud, cancellationToken);
                var estado = datos.FirstOrDefault()?.mensaje;
                var usuario = (datos.FirstOrDefault()?.mensaje2 ?? string.Empty).Trim().ToUpperInvariant();

                if (!valido || datos.Count == 0 ||
                    !string.Equals(estado, "OK", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(
                        "El restablecimiento no pudo validar al usuario: {Error}.",
                        error ?? estado);

                    return RestablecimientoGenerico();
                }

                if (string.IsNullOrWhiteSpace(usuario))
                {
                    _logger.LogWarning("El restablecimiento no devolvió el usuario.");
                    return RestablecimientoGenerico();
                }

                // 2) Enviar primero el correo. Si falla, la contraseña actual queda intacta.
                var claveTemporal = GenerarClaveTemporal();
                var basePublica = _configuration["Portal:PublicBaseUrl"]?.TrimEnd('/');
                var urlCambio = string.IsNullOrWhiteSpace(basePublica)
                    ? Url.Action("CambioContrasenia", "Home", null, Request.Scheme)
                    : $"{basePublica}/Home/CambioContrasenia";

                var envio = await _emailService.SendEmailAsync(
                    correoDestino: user.CORREO_ELECTRONICO.Trim(),
                    asunto: "RESTABLECIMIENTO DE CONTRASEÑA",
                    mensajeCuerpo: EmailTemplates.Restablecimiento(
                        usuario,
                        claveTemporal,
                        urlCambio ?? string.Empty));

                if (!envio.Exito)
                {
                    _logger.LogWarning(
                        "No se pudo enviar el correo de restablecimiento: {Mensaje}.",
                        envio.Mensaje);

                    return RestablecimientoGenerico();
                }

                // 3) Aplicar la contraseña temporal solo después de enviar el correo.
                solicitud.CONTRASENIA = claveTemporal;
                var (aplicado, _, errorAplicar) = await EjecutarUsuarioWebAsync(solicitud, cancellationToken);

                if (!aplicado)
                {
                    _logger.LogWarning(
                        "No se pudo aplicar la contraseña temporal: {Error}.",
                        errorAplicar);
                }

                return RestablecimientoGenerico();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error inesperado al restablecer la contraseña.");
                return RestablecimientoGenerico();
            }
        }

        private async Task<(bool Exito, List<objReponse> Datos, string? Error)> EjecutarUsuarioWebAsync(
            UsuarioWebRegistroRequest atributos,
            CancellationToken cancellationToken)
        {
            try
            {
                var apiRequest = new ApiRequest
                {
                    Application = "LoginServicios",
                    TransactionList = new List<TransactionRequest>
                    {
                        new TransactionRequest
                        {
                            TransactionName = "UsuarioWeb",
                            TransactionError = "",
                            TransactionLog = true,
                            TransactionAttributes = atributos
                        }
                    }
                };

                var json = JsonSerializer.Serialize(apiRequest);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _ApiClient.PostAsync("API/Transaction", content, cancellationToken);
                var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    return (false, new List<objReponse>(), $"HTTP {(int)response.StatusCode}");
                }

                var apiResponse = JsonSerializer.Deserialize<ApiResponse>(responseContent);

                if (apiResponse is null || apiResponse.ResponseCode != 1)
                {
                    return (false, new List<objReponse>(), apiResponse?.ResponseMessage ?? "Respuesta inválida");
                }

                var transaction = apiResponse.TransactionResponses?.FirstOrDefault();

                if (transaction is null || transaction.TransactionStatus != 1)
                {
                    return (false, new List<objReponse>(), transaction?.TransactionMessage ?? "Transacción fallida");
                }

                return (true, transaction.TransactionResults ?? new List<objReponse>(), null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al ejecutar UsuarioWeb para el restablecimiento.");
                return (false, new List<objReponse>(), "Error de comunicación");
            }
        }

        private const string MensajeContraseniaInvalida =
            "La contraseña debe tener mínimo 8 caracteres, al menos una letra y un número, y sin espacios.";

        // Misma política que valida el navegador en registro y cambio de contraseña.
        private static bool ContraseniaValida(string? contrasenia) =>
            !string.IsNullOrEmpty(contrasenia) &&
            contrasenia.Length <= 128 &&
            Regex.IsMatch(contrasenia, @"^(?=.*[A-Za-z])(?=.*\d)\S{8,}$");

        private static string GenerarClaveTemporal()
        {
            const string caracteres = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            const int longitud = 10;
            var resultado = new StringBuilder(longitud);

            for (var i = 0; i < longitud; i++)
            {
                resultado.Append(caracteres[RandomNumberGenerator.GetInt32(caracteres.Length)]);
            }

            return resultado.ToString();
        }
        private static string NormalizarCorreo(string correo) =>
            (correo ?? string.Empty).Trim().ToLowerInvariant();

        private static string GenerarCodigoOtp() =>
            RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        private string ObtenerClaveBloqueo(string usuario) =>
            PrefijoLoginBloqueo + NormalizarLogin(usuario) + ":" + ClienteIp();

        private static string NormalizarLogin(string usuario) =>
            (usuario ?? string.Empty).Trim().ToUpperInvariant();

        private string ClienteIp() =>
            HttpContext.Connection.RemoteIpAddress?.ToString() ?? "desconocido";

        private bool EstaBloqueado(string clave)
        {
            return _cache.TryGetValue<IntentosLogin>(clave, out var estado) &&
                   estado is not null &&
                   estado.BloqueadoHasta > DateTime.UtcNow;
        }

        private JsonResult CredencialesInvalidas(string clave)
        {
            var intentos = 1;

            if (_cache.TryGetValue<IntentosLogin>(clave, out var estado) && estado is not null)
            {
                intentos = estado.Intentos + 1;
            }

            var bloqueadoAhora = false;
            var bloqueadoHasta = DateTime.MinValue;

            if (intentos >= LoginMaxIntentos)
            {
                bloqueadoHasta = DateTime.UtcNow.AddMinutes(LoginBloqueoMinutos);
                intentos = 0;
                bloqueadoAhora = true;
            }

            _cache.Set(
                clave,
                new IntentosLogin(intentos, bloqueadoHasta),
                TimeSpan.FromMinutes(LoginBloqueoMinutos + 1));

            if (bloqueadoAhora)
            {
                _logger.LogWarning(
                    "Cuenta bloqueada temporalmente por intentos fallidos desde {IP}.",
                    ClienteIp());

                return ErrorGenerico(
                    "Demasiados intentos fallidos. Tu cuenta quedó bloqueada temporalmente. Intenta de nuevo en unos minutos.");
            }

            return ErrorGenerico("Usuario o contraseña incorrectos.");
        }

        [HttpGet]
        public  JsonResult CargarDatosUsuario()
        {
            var usuario = HttpContext.Session.GetObject<objReponse>("UsuarioSesion");
            return Json(new { Exito = true, Usuario = usuario });
        }

        [HttpPost]
        public IActionResult CerrarSesion()
        {
            HttpContext.Session.Clear();
            HttpContext.Response.Cookies.Delete(".Comapa.Session");
            return Json(new { ok = true });
        }
    }
}

