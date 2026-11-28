-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Comentarios de columna pendientes de VEOLIA_SEG.AUGE_LOGACCESO
-- odd/tasks/seguridad.md T7 (S3, L45)
--
-- En la base de pruebas F4-T3-LOGACCESO.sql se aplico con un bloque
-- abreviado que omitio estos 4 COMMENT ON COLUMN (texto exacto del
-- script principal). Solo documentan las columnas: no cambian datos,
-- permisos ni el funcionamiento de la API, y se pueden repetir.
-- Ejecutar conectado como TARIFICADOR_ADMIN, de a una sentencia con
-- Cmd/Ctrl+Enter, y anotar el resultado en ../BITACORA-BD.md.
-- ============================================================

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_EVENTO IS 'LOGIN | LOGOUT (F3 agrega los eventos de doble factor, RF-F4-4).';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_MOTIVO IS 'Motivo del fallo: USUARIO_INEXISTENTE, CLAVE_INCORRECTA, USUARIO_INACTIVO, SISTEMA_NO_ASIGNADO, SEGUNDO_FACTOR_INVALIDO (F3).';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_SISU_ID IS 'Usuario asociado; NULL si el correo digitado no existe.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_SUPERADMIN IS '1 = evento de un superadministrador (RF-F6-7).';

-- Verificacion: las 4 columnas con su comentario.
SELECT COLUMN_NAME, COMMENTS FROM ALL_COL_COMMENTS
WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO'
  AND COLUMN_NAME IN ('LOAC_EVENTO', 'LOAC_MOTIVO', 'LOAC_SISU_ID', 'LOAC_SUPERADMIN')
ORDER BY COLUMN_NAME;
