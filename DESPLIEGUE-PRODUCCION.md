# Despliegue del portal a producción

La guía completa (orden, migraciones de base, respaldos y reversa) está en el
repositorio de la API: **`comapainternet/DESPLIEGUE-PRODUCCION.md`**. Este archivo
resume lo que toca al portal.

## Requisitos previos

El portal se publica **al final**, cuando ya están:

1. Las migraciones de la base Comercial (`001`, `003`, `006`) y del Portal
   (`002`, `004`, `005`, `007`) aplicadas con
   `comapainternet/ComapaInternet.Api/Database/aplicar-migraciones.ps1`.
   El script `SQL/2026-12-05_ampliar_recuperacion_usuario_paso.sql` de este
   repositorio es el mismo que la migración `002` de la API.
2. La API nueva publicada. El portal envía la contraseña actual en "Actualizar
   datos" y el usuario o correo en "Cambiar contraseña"; la API anterior no los usa.

## Configuración

```powershell
.\preparar-config-portal.ps1 `
    -ApiBase https://<api-produccion>/ `
    -PortalPublico https://micuenta.comapavictoria.gob.mx `
    -AllowedHosts "micuenta.comapavictoria.gob.mx" `
    -EvoMerchant <merchant-produccion> `
    -EvoPasswordSecreto "Evo:PasswordProduccion" `
    -Salida .\publish\appsettings.Production.portal.json
```

- Sin parámetros genera la configuración de **pruebas** (192.168.0.199, merchant `TEST1114864`).
- Se niega a combinar un portal de producción con un merchant `TEST*`, y avisa si
  un merchant real se usa con un portal de pruebas.
- Los secretos (API key, usuario de servicio, contraseña de EVO, Resend) se leen
  de user-secrets; ver `CONFIGURACION.md` y `CORREO-RESEND.md`.
- `Portal:PublicBaseUrl` debe ser exactamente el host público.

## Publicación

```powershell
.\publicar-portal.ps1 -Salida .\publish\portal
```

Guardar una copia del sitio actual antes de reemplazarlo (para revertir) y
copiar el `appsettings.Production.json` generado junto al sitio.

## Pruebas después de publicar

Las de la sección 5 de la guía de la API: inicio de sesión, recuperación y cambio
de contraseña (temporal incorrecta y correcta), actualizar datos con contraseña
actual incorrecta y correcta, consulta de adeudo, y revisar la vista
`Internet.vw_PagoLinea_PorRevisar`.
