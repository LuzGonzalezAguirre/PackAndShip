# Pack And Ship — Fase 3: preparación de modelo y pruebas completas

**Objetivo:** impedir aperturas con configuraciones/reglas incompletas, explicar cómo recuperar pallets ya existentes y verificar que Q-Wall/duplicados no sufran regresiones.

- Sin migraciones SQL.
- No se escribe en CCS desde las pruebas automatizadas.
- No se modifica la lógica de autorizaciones implementada en las fases 1–2.
- No cambia la restricción de unicidad global; Q-Wall PASS y los controles SQL siguen siendo obligatorios.
- No forma parte del alcance Shipping Management.

## Cambios

1. Verificación del modelo en el selector y nuevamente **justo antes de abrir** un contenedor nuevo: BU correcta, configuración activa con niveles positivos/suma, regla activa única de 1 o 2 escaneos, mapeo correcto de los campos, longitud numérica, separador, prefijo SSI/cliente.
2. Nueva lectura de la regla y campos en CCS al verificar cada par de QR. Si cambió la versión/ID desde que se cargó en pantalla, se solicita volver a escanear; no se usa la regla anterior.
3. Un pallet `PARTIAL`, `CANCELLED`, `CLOSED` o `TRANSFERRED` no puede recuperarse intentando escanear su número: se muestra su estado y la acción permitida en Historial.
4. Un contenedor de un PN diferente no cambia automáticamente de modelo: si fue cancelado vacío, se dirige al flujo autorizado de la fase 1.
5. Pruebas puras automáticas en `tests/PackAndShip.Regression`, ejecutadas junto a la compilación WinForms en Windows CI.

## Para ejecutar local

Desde la raíz de PackAndShip:

```powershell
dotnet build PackAndShip/PackAndShip.vbproj -c Release
dotnet run --project tests/PackAndShip.Regression/PackAndShip.Regression.vbproj -c Release
```

## Validación manual necesaria en estación de pruebas

| # | Escenario | Resultado esperado |
|---|---|---|
| 1 | Modelo con configuración inactiva | No abre pallet nuevo; explica el problema |
| 2 | Modelo sin regla activa o sin campos | No abre pallet nuevo; no guarda piezas |
| 3 | Regla con segundo escaneo mal configurado | Bloquea antes de abrir |
| 4 | Cambiar regla desde Setup y después escanear | Exige volver a escanear con regla actual |
| 5 | Mismo modelo, configuración y regla correctas | Se abre normalmente |
| 6 | 1 escaneo SSI | Genera Serial Client y verifica Q-Wall |
| 7 | 2 escaneos SSI/Cliente iguales | Permite verificar PASS |
| 8 | 2 escaneos con series distintas | Rechaza; no empaca |
| 9 | Última inspección Q-Wall PASS después de FAIL | Permite cuando la segunda inspección está finalizada y autorizada |
| 10 | Última inspección Q-Wall FAIL/SCRAP o incompleta después de PASS | Rechaza; no usa PASS anterior |
| 11 | Última PASS con bandera sin firma de Calidad | Rechaza |
| 12 | Misma pieza dos veces en el mismo pallet | Rechaza y registra incidencia de duplicado |
| 13 | Misma pieza ya empacada en otro pallet | Rechaza y menciona otro pallet |
| 14 | Pallet PARTIAL | Muestra Historial > Reabrir parcial; tras autorizaciones puede continuar |
| 15 | Pallet CANCELLED vacío | Indica Historial > Corregir modelo vacío; exige autorizaciones |
| 16 | Pallet CLOSED/TRANSFERRED | Impide agregar piezas o reutilizar el código |
| 17 | Dos pallets con código igual o PN distinto | No crea otro, no modifica modelo previo |
| 18 | Corte de red durante verificación | Mantiene bloqueo CCS y reconciliación fase 2 |
| 19 | Cierre normal, cierre parcial, cancelación, reapertura y recancelación | Conserva auditoría y firmas; sin PK duplicada |

**Requisito de cierre:** compilación CI + pruebas puras aprobadas + pruebas con CCS en ambiente controlado. No fusionar a `master` ni llevar a producción sin esas validaciones.
