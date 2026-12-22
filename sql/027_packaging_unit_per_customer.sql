-- 027_packaging_unit_per_customer.sql
-- Ejecutar en CCS antes de instalar el cliente WinForms actualizado.
-- Configuracion de tipo de empaque por BU; no altera Q-Wall ni pallets existentes.
USE CCS;
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'dbo.ssi_PaS_BusinessUnitPackaging',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ssi_PaS_BusinessUnitPackaging (
        bu_id INT NOT NULL PRIMARY KEY
            REFERENCES dbo.ssi_BusinessUnits(bu_id),
        packaging_type VARCHAR(6) NOT NULL
            CONSTRAINT CK_ssi_PaS_BuPackaging_Type CHECK (packaging_type IN ('PALLET','BOX')),
        updated_at DATETIME2(3) NOT NULL
            CONSTRAINT DF_ssi_PaS_BuPackaging_Updated DEFAULT SYSUTCDATETIME(),
        updated_by_user_id INT NOT NULL
            REFERENCES dbo.ssi_PaS_Users(user_id)
    );
END;
GO

IF DATABASE_PRINCIPAL_ID(N'ssi_PaS_RuntimeRole') IS NOT NULL
BEGIN
    GRANT SELECT, INSERT, UPDATE ON OBJECT::dbo.ssi_PaS_BusinessUnitPackaging
        TO ssi_PaS_RuntimeRole;
END;
GO

-- Sin fila configurada el cliente conserva comportamiento PALLET.
SELECT b.bu_id, b.bu_name,
       COALESCE(p.packaging_type,'PALLET') AS packaging_type
FROM dbo.ssi_BusinessUnits b
LEFT JOIN dbo.ssi_PaS_BusinessUnitPackaging p ON p.bu_id=b.bu_id
ORDER BY b.bu_name;
