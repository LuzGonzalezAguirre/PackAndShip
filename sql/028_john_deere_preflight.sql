-- 028_john_deere_preflight.sql
-- SOLO LECTURA. No activa reglas ni modifica inspecciones Q-Wall.
USE CCS;
GO
SET NOCOUNT ON;

SELECT p.pn_id, p.ssiPN AS SSI_PN,
       p.volvoProductNumber AS Client_PN,
       b.bu_name AS Customer,
       COALESCE(bp.packaging_type,'PALLET') AS PackagingType,
       pc.total_pieces, pc.is_active AS PackagingActive
FROM dbo.ssi_PartNumbers p
JOIN dbo.ssi_BusinessUnits b ON b.bu_id=p.bu_id
LEFT JOIN dbo.ssi_PaS_BusinessUnitPackaging bp ON bp.bu_id=b.bu_id
LEFT JOIN dbo.ssi_PaS_PalletConfigurations pc ON pc.pn_id=p.pn_id
WHERE UPPER(REPLACE(b.bu_name,'_',' ')) LIKE '%JOHN%DEERE%'
ORDER BY p.ssiPN;

SELECT p.ssiPN AS SSI_PN, r.id AS RuleId,
       r.scan_count, r.is_active, r.requires_match,
       f.scan_index, f.field_target, f.extraction_mode,
       f.separator, f.value_position, f.fixed_length, f.prefix_value
FROM dbo.ssi_PartNumbers p
JOIN dbo.ssi_BusinessUnits b ON b.bu_id=p.bu_id
LEFT JOIN dbo.quality_pn_scan_rules r ON r.pn_id=p.pn_id AND r.bu_id=b.bu_id
LEFT JOIN dbo.quality_scan_fields f ON f.rule_id=r.id
WHERE UPPER(REPLACE(b.bu_name,'_',' ')) LIKE '%JOHN%DEERE%'
ORDER BY p.ssiPN,r.id,f.scan_index,f.id;

-- PackAndShip exige frameSN en scan_index=0 para un escaneo.
-- El seed 003 anterior propone volvoSerialNumber para John Deere;
-- esas reglas inactivas no deben activarse sin validar la etiqueta real
-- y su compatibilidad con Q-Wall/PackAndShip.
