-- ============================================================
-- F6 PERFIL SUPERADMIN: INDICADOR EN AUGE_SISUSUARIO
-- docs/requerimientos-seguridad-accesos.md §8 (RF-F6-1)
-- odd/tasks/seguridad.md T1 (S1, S5)
--
-- Indicador propio de superadministrador, independiente de los
-- items de menu (AUGE_USUAMENU / AUGE_MENU) y de los roles (F1):
--   0 = no es superadministrador (valor por defecto)
--   1 = superadministrador
-- Las filas existentes quedan en 0: ningun usuario obtiene el
-- perfil por este script. El primero se carga con
-- F6-T1-SEED_SUPERADMIN.sql.
--
-- Ejecutar con el usuario propietario de AUGE_SISUSUARIO.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

ALTER TABLE AUGE_SISUSUARIO ADD (
    SISU_SUPERADMIN NUMBER(1,0) DEFAULT 0 NOT NULL
);

ALTER TABLE AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_SUPERADMIN
    CHECK (SISU_SUPERADMIN IN (0, 1));

COMMENT ON COLUMN AUGE_SISUSUARIO.SISU_SUPERADMIN IS
    'F6 Perfil superadministrador: 1 = superadministrador, 0 = no. Independiente de menus y roles.';

-- Verificacion: debe devolver 0 superadministradores
SELECT COUNT(*) AS SUPERADMINS FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1;

-- Reversion (solo si se requiere deshacer el despliegue):
-- ALTER TABLE AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_SUPERADMIN;
-- ALTER TABLE AUGE_SISUSUARIO DROP COLUMN SISU_SUPERADMIN;
