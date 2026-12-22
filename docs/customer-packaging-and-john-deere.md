# Configuración Caja/Pallet por cliente y prueba John Deere

## Alcance

- Tipo de empaque por BU: `BOX` = Caja y `PALLET` = Pallet.
- Por defecto, todas las BU permanecen en Pallet hasta que Setup guarde otra opción.
- El escáner adapta los encabezados, indicadores y confirmación final a la selección de la BU.
- Historial muestra columnas **Código** y **Tipo** (Caja/Pallet).
- Los niveles, capacidades, estados SQL (`OPEN`, `CLOSED`, etc.), auditorías y reglas Q-Wall son los mismos; solamente cambia la terminología visual.
- El tipo es una preferencia **actual** de BU, no una foto histórica almacenada por contenedor. Cambiarlo cambiará el texto de registros anteriores de esa BU.
- El formato de identificación `P######` sigue dependiendo de Configuración general y no se modifica.

## Despliegue (CCS / WinForms)

1. Respaldar CCS y probar en un entorno de pruebas.
2. Ejecutar `sql/027_packaging_unit_per_customer.sql` en CCS **antes** de iniciar el WinForms nuevo. Crea solamente `ssi_PaS_BusinessUnitPackaging`.
3. Compilar con .NET 10 en Windows / Visual Studio.
4. En Setup > Configuración de empaque, seleccionar una BU (no "Todos los clientes"), escoger **Caja** o **Pallet**, y presionar **Guardar tipo de empaque**. Requiere `can_modify_setup`.
5. Las cantidades por modelo se siguen administrando con niveles y piezas por nivel en el panel derecho, sin cambios.
6. En el escáner, entrar a una estación de esa BU y seleccionar un modelo. Confirmar que el encabezado muestra `N.º DE CAJA` / `N.º DE PALLET` y el contador `PIEZAS POR CAJA` / `PIEZAS POR PALLET`.

## Prueba John Deere, sin alterar Q-Wall

1. Ejecutar `sql/028_john_deere_preflight.sql` (solo lectura) y revisar cada `ssiPN`, número de cliente, configuración de empaque, campos de regla y estado activo.
2. Seleccionar **John Deere** como BU de la estación. Si corresponde a caja, guardar Caja en Setup. Este paso NO altera los escaneos.
3. Configurar los niveles y la cantidad real del modelo concreto. No suponer tamaño de caja.
4. El validador actual de PackAndShip exige, para `scan_count=1`, **exactamente un campo `frameSN` de `scan_index=0`**. Exige prefijo SSI según el catálogo, parser `por_separador` compatible y `value_position=despues`; la serie del cliente es generada para vista previa, no para persistir en Q-Wall.
5. El seed `sql/003_seed_standard_scan_rules.sql` crea reglas **inactivas** de John Deere con el campo `volvoSerialNumber`. **Ese formato no satisface el validador de PackAndShip. No activar ni sustituir una regla Q-Wall sin revisar primero las etiquetas y los registros reales.**
6. Elegir un número de serie real con última inspección Q-Wall finalizada `PASS`, sin scrap y sin duplicados; verificar formato de ambos SN. Hacer el escaneo y comprobar que corresponde al `ssi_Products` correcto, el conteo del empaque y la trazabilidad.
7. Probar además un serial inexistente en Q-Wall y uno duplicado: ambos deben ser rechazados.

## Regresiones

- Volvo conserva Pallet por defecto y escaneo doble donde aplique.
- Cambiar Caja/Pallet no cambia `configuration_id`, `pn_id`, niveles, piezas ni autorizaciones.
- Un pallet existente se puede consultar por el mismo código.
- La clasificación por BU se actualiza al recargar la estación o consultar historial.
