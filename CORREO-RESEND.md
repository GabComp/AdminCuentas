# Correo transaccional con Resend

Dominio de envío: **comapavictoria.app**.

## Remitente y asuntos

| Flujo | Remitente | Asunto |
|---|---|---|
| Registro de usuario | `COMAPA Victoria <no-reply@comapavictoria.app>` | `Código de verificación` |
| Vinculación de cuentas | `COMAPA Victoria <no-reply@comapavictoria.app>` | `Código de verificación` |
| Recuperación de contraseña | `COMAPA Victoria <no-reply@comapavictoria.app>` | `RESTABLECIMIENTO DE CONTRASEÑA` |

- El código es de 6 dígitos y vence a los 10 minutos.
- La cuenta es solo de envío: las respuestas no se atienden.

## Estado actual del DNS

Verificado el 5 de diciembre de 2026:

- `_dmarc.comapavictoria.app` TXT: `v=DMARC1; p=none;`
- `resend._domainkey.comapavictoria.app` TXT: llave DKIM de Resend presente.
- `send.comapavictoria.app`: CNAME a `send.forge.rmta.net` con SPF propio.
- La raíz `comapavictoria.app` no tiene MX: **no recibe correo**.

El envío funciona con Resend por HTTPS; el DNS de DKIM/SPF ya está puesto y
Resend acepta `no-reply@comapavictoria.app`.

## Cloudflare (DNS)

El dominio está en Cloudflare; los registros se administran ahí:

**Dashboard → comapavictoria.app → DNS → Records**

Reglas importantes:

1. **No borres** los registros de Resend:
   - `send` (CNAME)
   - `resend._domainkey` (TXT)
   - El TXT de SPF que resuelve `send.comapavictoria.app`.
   Si Resend vuelve a pedir verificación, usa exactamente los valores que
   muestre su panel; la llave DKIM es única del dominio.
2. El CNAME `send` debe estar en **DNS only** (nube gris), **no** proxied
   (nube naranja). Si se proxifica, el SPF deja de resolver correctamente.
3. No agregues un segundo registro TXT con `v=DMARC1` o `v=spf1`: se deben
   **editar** los existentes, no duplicarlos.
4. TTL: `Auto` o `1 hora`.

### Recomendado: recibir reportes DMARC con Cloudflare Email Routing

Como la raíz no tiene MX, la forma más simple de tener un buzón
`dmarc@comapavictoria.app` es usar Email Routing (gratuito):

1. **Dashboard → comapavictoria.app → Email → Email Routing**.
2. Activar Email Routing y verificar el correo destino (por ejemplo, el buzón
   de TI).
3. Crear una dirección personalizada:
   - `dmarc@comapavictoria.app` → reenviar al buzón de TI.
4. Cloudflare agrega los registros MX necesarios en la raíz.
5. Editar el TXT `_dmarc` existente y dejarlo:

   ```text
   Nombre: _dmarc
   Tipo:   TXT
   Valor:  v=DMARC1; p=none; rua=mailto:dmarc@comapavictoria.app; adkim=r; aspf=r; pct=100
   ```

6. Si Cloudflare Email Routing agrega un SPF en la raíz, déjalo: el SPF de
   Resend vive en `send.comapavictoria.app` y no se estorban.

Los reportes llegan como XML adjuntos; conviene una regla/filtro en el buzón.
Si prefieren no administrarlos, dejen `p=none` sin `rua` (opción C) y retomen
DMARC más adelante.

### Alternativa sin Email Routing

Usar un buzón del dominio institucional y autorizar el destino externo:

```text
# En comapavictoria.app
Nombre: _dmarc
Tipo:   TXT
Valor:  v=DMARC1; p=none; rua=mailto:dmarc@comapavictoria.gob.mx; adkim=r; aspf=r; pct=100

# En comapavictoria.gob.mx
Nombre: _report._dmarc
Tipo:   TXT
Valor:  v=DMARC1
```

## DMARC recomendado

El registro actual (`p=none` sin `rua`) no rompe la entregabilidad, pero no envía
reportes. Para monitorear, actualizar el TXT de `_dmarc`:

### Opción A: buzón en el mismo dominio

Requiere crear `dmarc@comapavictoria.app` (con MX) o un alias que reciba.

```text
Nombre: _dmarc
Tipo:   TXT
Valor:  v=DMARC1; p=none; rua=mailto:dmarc@comapavictoria.app; adkim=r; aspf=r; pct=100
```

### Opción B: buzón externo (por ejemplo, el dominio institucional)

Si usarán `dmarc@comapavictoria.gob.mx`, además hay que autorizar el destino
externo en ese dominio:

```text
# En comapavictoria.app
Nombre: _dmarc
Tipo:   TXT
Valor:  v=DMARC1; p=none; rua=mailto:dmarc@comapavictoria.gob.mx; adkim=r; aspf=r; pct=100

# En comapavictoria.gob.mx (autorización de reportes externos)
Nombre: _report._dmarc
Tipo:   TXT
Valor:  v=DMARC1
```

### Opción C: sin reportes

Dejar el actual:

```text
v=DMARC1; p=none;
```

Es válido y seguro, pero no se recibirán reportes de alineación.

### Endurecimiento posterior

Después de 2 a 4 semanas sin fallas en los reportes:

1. `p=quarantine; pct=25`
2. `p=quarantine; pct=100`
3. `p=reject`

No pasar a `quarantine`/`reject` hasta confirmar que **todo** el correo legítimo
de `comapavictoria.app` sale por Resend y pasa DKIM/SPF.

## Verificar el registro

```powershell
Resolve-DnsName -Name _dmarc.comapavictoria.app -Type TXT
Resolve-DnsName -Name resend._domainkey.comapavictoria.app -Type TXT
Resolve-DnsName -Name send.comapavictoria.app -Type TXT
```

También se puede validar en MXToolbox o dmarcian. La propagación suele tardar
entre 5 y 30 minutos, según el TTL.

## Instrucciones para el usuario final

> **¿No encuentras el correo?**
>
> El código llega de **COMAPA Victoria** (`no-reply@comapavictoria.app`), con el
> asunto **“Código de verificación”** o **“RESTABLECIMIENTO DE CONTRASEÑA”**.
>
> 1. Revisa la bandeja de entrada.
> 2. Si no está, revisa **Spam / Correo no deseado** y **Promociones** (Gmail)
>    u **Otros** (Outlook).
> 3. Busca por `comapavictoria.app` o “COMAPA Victoria”.
> 4. Agrega `no-reply@comapavictoria.app` a contactos o remitentes seguros.
> 5. En correo corporativo, revisa la cuarentena o pide a TI permitir el
>    dominio `comapavictoria.app`.
> 6. El código vence en 10 minutos y no debe compartirse.

## Seguridad

- La API key de Resend vive solo en `appsettings.Production.json` del servidor.
- Si la key se comparte o se filtra, crear una nueva, actualizarla y revocar la
  anterior.
- Los reportes DMARC pueden contener IPs y asuntos; trátelos como información
  interna.
