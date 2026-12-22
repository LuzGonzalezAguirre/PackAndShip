-- 029_john_deere_43422_6_diagnostic.sql
-- SOLO LECTURA. Diagnóstico de regla actual y códigos reales de Q-Wall.
USE CCS;
GO
SET NOCOUNT ON;

-- 1) Regla activa e interpretación del primer QR.
SELECT
    p.pn_id, p.ssiPN AS SSI_PN, p.volvoProductNumber AS Client_PN,
    b.bu_name AS Cliente, r.id AS ReglaID,
    r.scan_count AS Escaneos, r.is_active AS ReglaActiva,
    f.id AS CampoID, f.scan_index, f.field_target,
    f.extraction_mode, f.separator, f.value_position,
    f.fixed_length, f.prefix_value
FROM dbo.ssi_PartNumbers p
JOIN dbo.ssi_BusinessUnits b ON b.bu_id=p.bu_id
LEFT JOIN dbo.quality_pn_scan_rules r
    ON r.pn_id=p.pn_id AND r.bu_id=p.bu_id
LEFT JOIN dbo.quality_scan_fields f ON f.rule_id=r.id
WHERE p.ssiPN='43422.6'
ORDER BY r.is_active DESC,r.id,f.scan_index,f.id;

-- 2) Ejemplos reales para verificar si el único QR coincide
-- con fpcaSN, y si Q-Wall sí almacena frameSN.
SELECT TOP (10)
    q.product_id, q.frameSN AS SSI_Serial,
    q.fpcaSN AS Client_Serial,
    i.inspection_id, i.overall_result, i.finished_at
FROM dbo.ssi_Products q
JOIN dbo.ssi_PartNumbers p ON p.pn_id=q.pn_id
OUTER APPLY (
    SELECT TOP (1) inspection_id, overall_result, finished_at
    FROM dbo.ssi_Inspections
    WHERE product_id=q.product_id
    ORDER BY COALESCE(started_at,finished_at) DESC,inspection_id DESC
) i
WHERE p.ssiPN='43422.6'
ORDER BY i.finished_at DESC,q.product_id DESC;

-- 3) Confirmar empaque y estado actual del lote de la prueba.
SELECT c.container_code, c.status, pn.ssiPN AS Modelo,
       cfg.total_pieces AS Capacidad,
       (SELECT COUNT(*)
        FROM dbo.ssi_PaS_ContainerPieces cp
        JOIN dbo.ssi_PaS_ContainerLevels l
          ON cp.container_level_id=l.container_level_id
        WHERE l.container_id=c.container_id) AS Piezas
FROM dbo.ssi_PaS_Containers c
JOIN dbo.ssi_PaS_PalletConfigurations cfg
  ON cfg.configuration_id=c.configuration_id
JOIN dbo.ssi_PartNumbers pn ON pn.pn_id=cfg.pn_id
WHERE c.container_code='P982046';
