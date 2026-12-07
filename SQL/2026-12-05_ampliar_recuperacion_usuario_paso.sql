-- Amplía la columna que guarda el hash de la contraseña temporal de recuperación.
-- El hash PBKDF2-SHA256 actual mide ~100 caracteres y no cabe en nvarchar(20).
-- Ejecutar en la base del portal (comapavictoria_TEST en pruebas y la base
-- equivalente en producción), con un usuario que pueda alterar la tabla.

SET NOCOUNT ON;

IF COL_LENGTH('dbo.MAE_USUARIO_WEB', 'RECUPERACION_USUARIO_PASO') < 510
BEGIN
    ALTER TABLE dbo.MAE_USUARIO_WEB
        ALTER COLUMN RECUPERACION_USUARIO_PASO nvarchar(255) NULL;

    PRINT 'RECUPERACION_USUARIO_PASO ampliada a nvarchar(255).';
END
ELSE
BEGIN
    PRINT 'RECUPERACION_USUARIO_PASO ya tiene longitud suficiente.';
END
