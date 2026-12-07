' Messages describe the existing CCS state; they never propose SQL deletes
' or silently reassign a pallet number to another model.
Public NotInheritable Class PalletStatusMessages
    Private Sub New()
    End Sub

    Public Shared Function ForExisting(code As String, status As String) As String
        Dim pallet = If(code, "el pallet").Trim()
        Select Case If(status, "").Trim().ToUpperInvariant()
            Case "OPEN"
                Return "El pallet " & pallet & " está abierto y puede continuar."
            Case "PARTIAL"
                Return "El pallet " & pallet & " está PARCIAL. Abre Historial de pallets, " &
                       "selecciónalo y usa 'Reabrir parcial' con las autorizaciones requeridas."
            Case "CANCELLED"
                Return "El pallet " & pallet & " está CANCELADO. No se puede abrir " &
                       "escaneándolo. Si está vacío y el modelo era incorrecto, " &
                       "usa Historial > Corregir modelo vacío con autorizaciones."
            Case "CLOSED"
                Return "El pallet " & pallet & " está CERRADO. " &
                       "No se pueden agregar piezas ni reutilizar su número."
            Case "TRANSFERRED"
                Return "El pallet " & pallet & " está TRANSFERIDO. " &
                       "Consulta Historial; no se puede reutilizar este código."
            Case Else
                Return "El pallet " & pallet & " tiene estado '" & status &
                       "' en CCS. No se permite continuar sin revisión."
        End Select
    End Function
End Class
