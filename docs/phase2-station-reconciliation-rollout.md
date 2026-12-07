# Fase 2: conciliación segura de estación, CCS y errores de red

Estado: rama de desarrollo, sin despliegue. No requiere migración SQL adicional.

## Cambios
- El monitor de CCS consulta el estado del pallet de la estación en cada reconexión/poll.
- Si CCS indica que el pallet está terminado o fue eliminado, libera el bloqueo local SOLO si no hay escritura SQL o rechazo sin conciliar. Si sigue OPEN, reconstruye selección y contadores desde CCS.
- Ante una pieza/nivel/cierre con respuesta desconocida se consulta CCS: si ya está confirmado se limpia el registro local; si no puede demostrarse, se exige revisión. **Nunca se reenvía automáticamente un escaneo ni un cierre físico**.
- Solo los errores SQL de negocio explícitamente rechazados pueden descartarse después de otra consulta; un timeout ambiguo no se descarta.
- Si la conexión falla, la estación deshabilita los controles de escritura. No se guarda ninguna pieza sin respuesta de CCS.
- Las acciones autorizadas (cancelación, parcial, reapertura, modelo vacío) consultan su solicitud original al perder respuesta; un resultado COMPLETED con el mismo request_id/actor/acción/modelo se reconoce sin repetir la acción.
- Para un rechazo guardado localmente, el botón del estado CCS revisa primero el token idempotente exacto. Si no está registrado, ofrece enviar el mismo token solo con confirmación del operador que lo originó.
- Log técnico rotativo en LocalAppData/SSI/PackAndShip/station-recovery.log (1 MB por archivo; sin contraseñas, QR ni cadenas SQL). La auditoría de fabricación y las autorizaciones siguen siendo las tablas SQL de CCS.

## Pruebas de aceptación obligatorias en estación de pruebas
1. Abrir pallet de prueba y escanear; bloquear red y verificar que no sea posible registrar una pieza, cerrar nivel o abrir otro pallet.
2. Restablecer CCS; confirmar que el mismo OPEN reaparece, con sus piezas, niveles, modelo y bloqueo local.
3. Cancelar un pallet vacío desde otra estación; tras reconciliar, el bloqueo antiguo se libera y los contadores quedan en cero.
4. Corregir modelo de un pallet vacío y reabrirlo; en la estación que conservaba el pallet, confirmar modelo y niveles actualizados.
5. Reabrir desde historial un PARTIAL y consultar desde la estación con código retenido; debe reaparecer OPEN con piezas originales.
6. Eliminar un pallet de prueba en CCS mientras está bloqueado localmente, SIN operaciones pendientes; la estación debe liberar el bloqueo al confirmar su ausencia.
7. Simular caída después de commit de ADD_PIECE: al reconectar, no se inserta otra pieza y se resuelve el intento si se prueba que ya estaba confirmado.
8. Simular caída ANTES del commit de ADD_PIECE: el intento permanece para revisión, sin reenvío silencioso ni pérdida del JSON local.
9. Simular fallo conocido de Q-Wall/UNIQUE: se puede revisar y descartar solo después de confirmar rechazo transaccional; la incidencia se preserva.
10. Rechazo local no enviado: el operador de origen confirma el envío y el evento solo aparece una vez en CCS; otro usuario no puede reenviarlo como propio.
11. Perder la respuesta después de COMPLETED en cualquiera de las acciones de pallet: reabrir el modal y verificar el request original, sin crear otra solicitud ni repetir el cierre.
12. Verificar que ni los datos de QR ni las contraseñas aparezcan en station-recovery.log.
13. Regresión: un/dos escaneos, último Q-Wall PASS, nivel lleno, cierre completo, parcial, cancelación y autorización de Calidad/Producción.

No fusionar a master ni desplegar a producción antes de completar pruebas en Windows y CCS.
