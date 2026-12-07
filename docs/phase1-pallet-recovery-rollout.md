# Fase 1: recuperación de pallets

Estado: código en rama de desarrollo; NO desplegado en CCS ni probado en Windows.

## Instalación en staging
1. Respaldar/restaurar CCS en un entorno de pruebas. Detener las estaciones durante la migración.
2. Verificar que las migraciones 017–022 ya existen en CCS.
3. Ejecutar sql/026_pallet_recovery_and_repeat_partial.sql en staging.
4. Confirmar que las tablas ssi_PaS_PartialClosures y ssi_PaS_EmptyPalletCancellations mantienen todas sus filas históricas, pero su PK ahora es partial_closure_id o cancellation_id respectivamente.
5. Compilar en Windows con .NET 10 SDK: dotnet build PackAndShip/PackAndShip.vbproj -c Release.
6. Instalar en una estación de pruebas y validar todos los escenarios siguientes antes de master o producción.

## Nuevas acciones desde Historial de pallets
- Reabrir parcial: seleccionar pallet PARTIAL que aún no llega al total. Solicitud REOPEN_PARTIAL con aprobaciones; conserva todas las piezas y los niveles.
- Corregir modelo vacío: seleccionar pallet CANCELLED con cero piezas, seleccionar otro modelo activo de la misma BU. Solicitud CORRECT_EMPTY_MODEL con aprobaciones; reconstruye niveles y reabre con el mismo código.
- Cada solicitud requiere nuevas aprobaciones de los departamentos configurados. El mismo usuario no puede solicitar y aprobar, ni aprobar dos departamentos.
- Las correcciones quedan registradas en ssi_PaS_PackingAudit. Las autorizaciones anteriores permanecen en historial.
- Si existen operaciones SQL o rechazos sin conciliar en la estación, se bloquea la recuperación.

## Pruebas de aceptación
1. Cancelar un pallet sin piezas en modelo A, cambiarlo a B mediante autorización: mismo contenedor OPEN, niveles/total de B.
2. Intentar cambiar a modelo de otra BU o sin configuración/regla activa: rechazo y rollback.
3. Intentar corregir un pallet con piezas, niveles cerrados, rechazos o transferencias: rechazo y rollback.
4. Cerrar PARTIAL con 7/8, reabrir y completar: 8/8, conservar 7 piezas y sus registros originales.
5. Reabrir PARTIAL y cerrar PARTIAL otra vez: ahora hay dos filas históricas de cierre; no hay error de llave primaria.
6. Cancelar vacío, corregir modelo y volver a cancelar: debe conservar dos cancelaciones autorizadas.
7. Confirmar que historial muestra una fila por pallet, el último cierre parcial y la auditoría de todas las acciones.
8. Probar falta de autorización, rechazo activo, intento de reapertura de pallet transferido y doble aprobación del mismo usuario.
9. Confirmar regresiones: Q-Wall PASS, uno/dos escaneos, duplicados, cierre de niveles y cierre completo.
10. Simular desconexión al confirmar: revisar estado de CCS antes de volver a intentar.

## Componentes modificados
- SQL: 026_pallet_recovery_and_repeat_partial.sql.
- WinForms: PalletHistoryForm.vb (nuevas acciones), PalletActionAuthorizationForm.vb.
- Data: PalletActionAuthorizationData.vb (dos nuevos procedimientos), PaSHistoryData.vb (último cierre).
- No se modificó la lógica de empaquetado de piezas ni las reglas de escaneo.

IMPORTANTE: Este desarrollo no sustituye la migración ni la compilación de pruebas. No fusionar o desplegar a producción sin validación en una copia de CCS.
