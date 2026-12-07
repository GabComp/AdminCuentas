# Revisión de seguridad del pago en línea — 5 de diciembre de 2026

Comparación entre `PrototipoWebSitioComapa` y el portal actual
(`AdminCuentas` + `ComapaInternet.Api`).

## Resumen ejecutivo

El flujo es prácticamente el mismo: consulta de adeudo, inicio de sesión EVO,
retorno con `resultIndicator`, validación de la orden y aplicación del pago.
El portal actual ya tenía mejores controles de sesión, antiforgery, CSP y
rate limiting, pero **la validación del retorno de EVO era más débil que la del
prototipo**. Se corrigió.

## Comparativa de controles

| Control | Prototipo | Portal actual | Comentario |
|---|---|---|---|
| Reconsulta del adeudo en servidor al iniciar | Sí | Sí | No se confía en el importe del navegador |
| `resultIndicator` contra la sesión | Sí | Sí | Correcto |
| Orden EVO `result=SUCCESS` | Sí | Sí | Correcto |
| Estado `CAPTURED/AUTHORIZED` | Sí | **No (corregido)** | El prototipo ya lo exigía |
| Transacción `PAYMENT/AUTHORIZATION` exitosa | Sí | **No (corregido)** | Evita aceptar un 3DS fallido |
| Moneda obligatoria `MXN` | Sí | **Opcional (corregido)** | Ahora es obligatoria |
| Importe obligatorio y coincidente | Sí | **Opcional (corregido)** | Ahora es obligatorio |
| Antigüedad máxima de la orden | No | Sí (60 min) | Mejor en el actual |
| `ResponseCache(NoStore)` en retorno/comprobante | No | Sí | Mejor en el actual |
| Nombre del titular en consulta pública | Completo | Enmascarado | Mejor en el actual |
| Nombre completo en `/api/pago/iniciar` | Sí | **No (corregido)** | Fuga de privacidad corregida |
| Antiforgery global | No (corregido) | Sí | Ahora ambos |
| CSP | `unsafe-inline` (corregido para scripts) | Nonces | Ambos con nonce en scripts |
| `X-Frame-Options` / `frame-ancestors` | `SAMEORIGIN` / `self` (corregido) | `DENY` / `none` | Ahora ambos `DENY`/`none` |
| `Referrer-Policy` | `strict-origin-when-cross-origin` (corregido) | `no-referrer` | Ahora ambos `no-referrer` |
| Rate limit consulta / inicio | 20/min / 5/min | 12/min / 5/5 min | Mejor en el actual |
| JWT en llamadas del portal a la API | Opcional (agregado) | Sí (`ApiTokenHandler`) | Ambos envían JWT |
| API de pagos exige JWT | **Sí (activado)** | **Sí (activado)** | API key + JWT |
| Logs de token/API | `Console.WriteLine` (corregido) | No | Ambos limpios |

## Hallazgos

### 1. Crítico — Validación insuficiente del retorno de EVO (corregido)

El portal actual solo comprobaba `result=SUCCESS`, el `id` y, de forma
**opcional**, moneda e importe. No verificaba:

- `status` de la orden (`CAPTURED`/`AUTHORIZED`),
- que existiera una transacción `PAYMENT`/`AUTHORIZATION` con `result=SUCCESS`.

EVO puede devolver `result=SUCCESS` incluso cuando la autenticación 3DS falla;
el prototipo ya lo contemplaba y el portal actual no. Se portaron las
validaciones:

- `Pages/PagoRetorno.cshtml.cs`: estado, transacción, moneda obligatoria e
  importe obligatorio.
- `Models/PagoEnLinea/EvoModels.cs`: se agregaron `Status` y `Transactions`
  (`transaction` en el JSON de EVO).
- Prueba unitaria de deserialización en
  `AdministradorDeCuentas.Tests/EvoOrderResponseTests.cs`.

### 2. Alto — API de pagos solo con API key (resuelto)

Se agregó `[Authorize]` a `PagosController`; ahora exige **JWT de servicio +
API key**. El ciudadano no ve ningún paso adicional: el servidor del sitio
público (o AdminCuentas) obtiene el token y lo adjunta.

- Prueba directa: sin JWT la API responde **401**; con JWT + API key, **200**.
- `SubirPagosMasivo`, que llamaba `AplicarPago` sin autenticación, ya no se usa.
- El prototipo obtiene el token con `ApiSettings:RecibosLoginUser` y
  `ApiSettings:RecibosLoginPassword`; AdminCuentas ya los tenía.
- En producción debe existir el usuario de servicio en `Auth:Users` de la API y
  configurarse en ambos sitios.

Capas adicionales recomendadas (sin fricción para el usuario):

1. **Allowlist de IP/WAF** para `/api/pagos/*`: solo las IP de los sitios.
2. **Claves separadas** para sitio público, AdminCuentas y herramientas
   internas; rotación periódica.
3. **Firma HMAC** con timestamp/nonce si se quiere una capa más.
4. Mantener rate limits, idempotencia y monitoreo de `AplicarPago`.

### 3. Alto — Posible reutilización del id de orden EVO

En agua, `IdOrdenCompra` es cuenta + folio del recibo; mientras no se pague no
se repite, y si ya se pagó el banco/API lo rechaza. Es aceptable.

En **constancia** no existe folio de recibo: ahora se genera un id único con
GUID (`C{idConstancia}-{16 hex}`) en el portal actual. Así se evita reutilizar
una orden EVO.

Recomendaciones adicionales:

- Verificar en la API que `COrdenCompra` no tenga ya un pago aplicado.
- Probar dos intentos seguidos sobre la misma cuenta.

### 4. Medio — Enumeración de cuentas y datos del titular

Ambos permiten consultar cualquier cuenta por número y devuelven importe y
validez. El prototipo devolvía el **nombre completo**; el actual lo enmascara.
Se corrigió también el endpoint `POST /api/pago/iniciar` del portal actual y
el prototipo ahora enmascara en `obtener-adeudo` e `iniciar`.

El rate limit reduce la enumeración. No se agregó CAPTCHA porque el negocio
prefiere no añadir fricción; se puede usar un reto adaptativo solo si se detecta
abuso.

Recomendaciones:

- Mantener el nombre enmascarado en **todas** las respuestas públicas.
- Monitorear patrones de consulta por IP y activar un reto adaptativo si hay
  ráfagas anómalas.
- No diferenciar demasiado entre “cuenta no existe” y “sin adeudo”.

### 5. Medio — Idempotencia/replay en `AplicarPago`

La aplicación definitiva depende de `COrdenCompra`. Si la API no rechaza una
orden ya aplicada, un reintento del retorno podría duplicar el abono.

Recomendaciones:

- Índice/validación única por `COrdenCompra`.
- Responder de forma idempotente si la orden ya fue aplicada.
- No reutilizar la misma orden EVO para intentos distintos.

### 6. Problemas del prototipo (corregidos)

- `EmpresaController`, `PrensaComunicacionController` y
  `TransparenciaController` hacían `Console.WriteLine(apiRequest)` y de la
  respuesta: **se eliminaron**; ya no se expone el token en logs.
- Sus `[HttpPost]` de MVC no tenían antiforgery: **se agregó el filtro global**
  `AutoValidateAntiforgeryToken`, un meta `csrf-token` en el layout, `$.ajaxSetup`
  en `site.js` y el token explícito en el formulario de Tarifario.
- CSP con `'unsafe-inline'`: **se cambió a nonce** para `script-src`; se
  agregaron nonces a los scripts inline y se quitaron los `onclick/onchange`
  inline de `PagoCompletado`, `NivelPresas` y `DondePagar`.
- `PagoRetorno`/`PagoCompletado` sin `NoStore`: **agregado**.
- `PagoRetorno` sin límite de antigüedad: **agregado** (60 minutos) y validación
  de cuenta/importe/orden/indicador.
- `RecibosApiService` no agregaba JWT: **se agregó un handler opcional**; si se
  configuran `ApiSettings:RecibosLoginUser` y `RecibosLoginPassword`, envía JWT.
- `AllowedHosts: "*"`: **cambiado** a
  `comapavictoria.gob.mx;www.comapavictoria.gob.mx;localhost`.
- El nombre del titular se devolvía completo en `obtener-adeudo` e `iniciar`:
  **ahora se enmascara** en las respuestas públicas.

## Cambios aplicados en `PrototipoWebSitioComapa`

- `Program.cs`:
  - filtro global `AutoValidateAntiforgeryToken` en MVC,
  - CSP con nonce para `script-src`, `X-Frame-Options: DENY`,
    `frame-ancestors 'none'`, `Referrer-Policy: no-referrer`,
  - `AddMemoryCache` y registro de `RecibosAuthService`/`ApiTokenHandler`,
  - `AllowedHosts` real en `appsettings.json`.
- `Pages/Shared/_Layout.cshtml`: meta `csrf-token`.
- `wwwroot/js/site.js`: `$.ajaxSetup` con `RequestVerificationToken`.
- `Pages/pago-en-linea.cshtml`, `PagoCompletado.cshtml`,
  `Agua/NivelPresas.cshtml`, `Areas/DetalleNoticia.cshtml`,
  `AtencionUsuarios/DondePagar.cshtml`: nonces y eliminación de handlers
  inline.
- `PagoRetorno.cshtml.cs`/`PagoCompletado.cshtml.cs`: `NoStore`, antigüedad de
  sesión y validación de la orden pendiente.
- `PagoEnLineaController.cs`: nombre enmascarado en `obtener-adeudo` e
  `iniciar`.
- `Services/RecibosAuthService.cs` y `Services/ApiTokenHandler.cs`: JWT
  opcional para la API.
- `EmpresaController.cs`, `PrensaComunicacionController.cs`,
  `TransparenciaController.cs`: sin `Console.WriteLine` de token/respuestas.
- `AtencionUsuarios/Tarifario.cshtml`: token antiforgery explícito.

Verificado: build correcto, consulta de adeudo con antiforgery, POST de
Tarifario, páginas con CSP nonce sin errores de consola, nombre enmascarado.

## Lo que ya está mejor en el portal actual

- Antiforgery global en POST/PUT/PATCH/DELETE.
- CSP con nonces y sin `unsafe-inline` para scripts.
- `X-Frame-Options: DENY`, `frame-ancestors 'none'`, `no-referrer`.
- Sesión con caducidad, `Secure`/`HttpOnly`/`SameSite=Lax`.
- `NoStore` en retorno y comprobante.
- Nombre enmascarado en la consulta pública.
- Rate limits más estrictos.
- JWT en el cliente de la API (aunque falta exigirlo en la API).
- Validación estricta del retorno EVO (después de esta revisión).

## Prioridad sugerida

1. Allowlist de IP/WAF para `/api/pagos/*` y claves separadas por consumidor.
2. Rotar API key, contraseña del usuario `test` y API key de Resend (estuvieron
   en `publish/`, que ya se dejó de rastrear).
3. Aplicar la migración SQL de recuperación en producción.
4. Probar dos intentos de pago sobre la misma cuenta y confirmar idempotencia.
5. Agregar un reto adaptativo a la consulta pública solo si se detecta abuso.
6. Completar el nonce en `style-src` si se quiere eliminar por completo
   `unsafe-inline` (hoy queda solo para estilos inline; el riesgo XSS de
   `script-src` ya está cerrado).

## Verificación

- Portal AdminCuentas: **6/6** pruebas (se agregó la de deserialización de EVO).
- API: **29/29**.
- Compilación sin errores en ambos proyectos.
- `PagosController`: sin JWT responde **401**; con JWT + API key responde
  **200**. El sitio público y AdminCuentas consultan adeudo correctamente con
  el token de servicio.
- La orden real `C472194059` de EVO se usó como referencia: `status=CAPTURED`,
  `currency=MXN`, `amount=204.13`, transacciones `AUTHENTICATION` y `PAYMENT`
  exitosas.
- Prueba end-to-end con la orden `C476190809` (`CAPTURED`, `MXN 204.13`):
  el portal aplicó la constancia, mostró el comprobante y la dejó en estatus 2
  con folio de pago. Los datos de prueba se eliminaron después.
- Prototipo: build correcto; consulta de adeudo con antiforgery, POST de
  Tarifario, mapa de DondePagar y páginas con CSP nonce sin errores de consola;
  nombre enmascarado (`T*** I********`).
