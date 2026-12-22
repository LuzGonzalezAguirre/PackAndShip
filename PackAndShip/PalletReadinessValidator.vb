Imports System.Linq

' Preflight shared by the model selector and the exact instant a NEW pallet opens.
' Pure validation: no CCS writes, Q-Wall bypasses or changes to existing pallets.
Public NotInheritable Class PalletReadinessValidator
    Private Sub New()
    End Sub

    Public Shared Function GetProblem(part As PaSPart,
                                      configuration As PalletConfiguration,
                                      rule As ScanRuleRecord,
                                      fields As IEnumerable(Of ScanFieldRecord),
                                      customerId As Integer) As String
        If part Is Nothing OrElse part.Id <= 0 Then
            Return "Selecciona un modelo válido antes de abrir el empaque."
        End If
        If Not part.BusinessUnitId.HasValue OrElse
           part.BusinessUnitId.Value <> customerId Then
            Return "El modelo no pertenece al cliente configurado en esta estación."
        End If
        If configuration Is Nothing OrElse Not configuration.IsActive OrElse
           configuration.PartId <> part.Id Then
            Return "El modelo " & part.Number & " no tiene configuración de empaque activa."
        End If
        If configuration.Levels Is Nothing OrElse configuration.Levels.Count = 0 OrElse
           configuration.Levels.Any(Function(q) q <= 0) OrElse
           configuration.Levels.Sum(Function(q) CLng(q)) <> CLng(configuration.TotalPieces) Then
            Return "Los niveles del empaque no corresponden a la cantidad total configurada."
        End If
        If rule Is Nothing OrElse Not rule.IsActive OrElse rule.PartId <> part.Id OrElse
           rule.CustomerId <> customerId Then
            Return "El modelo " & part.Number & " no tiene una regla de escaneo activa para este cliente."
        End If
        If rule.ScanCount <> 1 AndAlso rule.ScanCount <> 2 Then
            Return "La regla de este modelo debe utilizar uno o dos escaneos."
        End If
        If String.IsNullOrWhiteSpace(part.Number) OrElse
           String.IsNullOrWhiteSpace(part.ClientNumber) Then
            Return "El modelo requiere los números de parte SSI y del cliente en el catálogo."
        End If

        Dim items = If(fields, Enumerable.Empty(Of ScanFieldRecord)()).ToList()
        If items.Count = 0 OrElse items.Any(Function(f) f Is Nothing) Then
            Return "La regla de escaneo no contiene campos válidos."
        End If
        If items.Any(Function(f) f.ScanIndex < 0 OrElse f.ScanIndex >= rule.ScanCount) Then
            Return "La regla contiene campos asignados a un escaneo inexistente."
        End If
        If items.Any(Function(f) f.ExtractionMode <> "por_separador" OrElse
                                        f.ValuePosition <> "despues") Then
            Return "La regla utiliza una extracción no compatible con Pack And Ship."
        End If
        If items.Any(Function(f) Not New String() {
                          "espacio", "guion", "apostrofe", "guion_bajo", "pipe",
                          "custom", "ninguno"}.Contains(f.Separator)) Then
            Return "La regla contiene un separador no compatible."
        End If
        If items.Any(Function(f) f.Separator = "custom" AndAlso
                                        String.IsNullOrEmpty(f.SeparatorCustom)) Then
            Return "La regla tiene un separador personalizado vacío."
        End If
        If items.Any(Function(f) Not f.FixedLength.HasValue OrElse
                                        f.FixedLength.Value <= 0) Then
            Return "Todos los campos requieren una longitud numérica positiva."
        End If
        If items.Any(Function(f) f.FieldTarget <> "frameSN" AndAlso
                                        f.FieldTarget <> "volvoSerialNumber" AndAlso
                                        f.FieldTarget <> "descartado") Then
            Return "La regla contiene un campo de serie que Pack And Ship no reconoce."
        End If
        Dim main = items.Where(Function(f) f.FieldTarget = "frameSN").ToList()
        Dim client = items.Where(Function(f) f.FieldTarget = "volvoSerialNumber").ToList()
        Dim isJohnDeere = String.Equals(part.BusinessUnit.Trim(), "JOHN DEERE",
                                         StringComparison.OrdinalIgnoreCase)
        Dim clientOnlyScan = rule.ScanCount = 1 AndAlso isJohnDeere AndAlso
                             main.Count = 0 AndAlso client.Count = 1 AndAlso
                             items.Count = 1 AndAlso client(0).ScanIndex = 0
        If Not clientOnlyScan Then
            If main.Count <> 1 OrElse main(0).ScanIndex <> 0 Then
                Return "El primer escaneo debe extraer exactamente una serie SSI (frameSN)."
            End If
        End If
        If rule.ScanCount = 1 Then
            If Not clientOnlyScan AndAlso client.Count <> 0 Then
                Return "Una regla de escaneo SSI único no puede pedir una segunda serie del cliente."
            End If
        ElseIf client.Count <> 1 OrElse client(0).ScanIndex <> 1 Then
            Return "El segundo escaneo debe extraer exactamente una serie del cliente."
        End If
        For Each field In items.Where(Function(f) f.FieldTarget <> "descartado")
            Dim expected = If(field.FieldTarget = "frameSN", part.Number, part.ClientNumber)
            If Not String.IsNullOrWhiteSpace(field.PrefixValue) AndAlso
               Not String.Equals(field.PrefixValue.Trim(), expected.Trim(),
                                 StringComparison.OrdinalIgnoreCase) Then
                Return "El prefijo de la regla no coincide con el número de parte del catálogo."
            End If
        Next
        Return ""
    End Function
End Class
