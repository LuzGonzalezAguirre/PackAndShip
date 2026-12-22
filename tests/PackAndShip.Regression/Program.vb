Imports System
Imports System.Collections.Generic
Imports System.Linq

' Test-only data contracts: the production definitions are SQL-backed.
' Compile the actual pure validators in this project without connecting CCS.
Public Class PaSPart
    Public Property Id As Integer
    Public Property Number As String = ""
    Public Property ClientNumber As String = ""
    Public Property BusinessUnitId As Integer?
    Public Property BusinessUnit As String = ""
End Class

Public Class PalletConfiguration
    Public Property PartId As Integer
    Public Property TotalPieces As Integer
    Public Property IsActive As Boolean = True
    Public Property Levels As New List(Of Integer)()
End Class

Public Class ScanRuleRecord
    Public Property Id As Integer
    Public Property PartId As Integer
    Public Property CustomerId As Integer
    Public Property ScanCount As Integer
    Public Property IsActive As Boolean
    Public Property UpdatedAt As DateTime
End Class

Public Class ScanFieldRecord
    Public Property ScanIndex As Integer
    Public Property ExtractionMode As String = "por_separador"
    Public Property FieldTarget As String = ""
    Public Property Separator As String = "espacio"
    Public Property SeparatorCustom As String = ""
    Public Property ValuePosition As String = "despues"
    Public Property FixedLength As Integer? = 11
    Public Property PrefixValue As String = ""
    Public Property SequenceOrder As Integer
End Class

Module Program
    Private failures As Integer
    Private passed As Integer

    Private Sub Test(name As String, action As Action)
        Try
            action()
            passed += 1
            Console.WriteLine("PASS " & name)
        Catch ex As Exception
            failures += 1
            Console.Error.WriteLine("FAIL " & name & ": " & ex.Message)
        End Try
    End Sub

    Private Sub AssertEqual(expected As String, actual As String)
        If Not String.Equals(expected, actual, StringComparison.Ordinal) Then
            Throw New Exception("Esperado: '" & expected & "' / Actual: '" & actual & "'")
        End If
    End Sub

    Private Sub AssertContains(expected As String, actual As String)
        If actual Is Nothing OrElse actual.IndexOf(expected, StringComparison.OrdinalIgnoreCase) < 0 Then
            Throw New Exception("No contiene '" & expected & "': " & actual)
        End If
    End Sub

    Private Function Part() As PaSPart
        Return New PaSPart With {
            .Id = 7, .Number = "43306.6", .ClientNumber = "24726240-P02",
            .BusinessUnitId = 3, .BusinessUnit = "VOLVO"
        }
    End Function

    Private Function Config() As PalletConfiguration
        Return New PalletConfiguration With {
            .PartId = 7, .TotalPieces = 16,
            .Levels = New List(Of Integer) From {8, 8}
        }
    End Function

    Private Function Rule(Optional count As Integer = 2) As ScanRuleRecord
        Return New ScanRuleRecord With {
            .Id = 20, .PartId = 7, .CustomerId = 3,
            .IsActive = True, .ScanCount = count
        }
    End Function

    Private Function Field(target As String, scanIndex As Integer) As ScanFieldRecord
        Return New ScanFieldRecord With {
            .FieldTarget = target, .ScanIndex = scanIndex
        }
    End Function

    Private Function Fields(Optional count As Integer = 2) As List(Of ScanFieldRecord)
        Dim values As New List(Of ScanFieldRecord) From {Field("frameSN", 0)}
        If count = 2 Then values.Add(Field("volvoSerialNumber", 1))
        Return values
    End Function

    Private Function Problem(Optional count As Integer = 2) As String
        Return PalletReadinessValidator.GetProblem(Part(), Config(), Rule(count), Fields(count), 3)
    End Function

    Private Function DeerePart() As PaSPart
        Return New PaSPart With {
            .Id = 88, .Number = "43422.6", .ClientNumber = "RE123",
            .BusinessUnitId = 6, .BusinessUnit = "JOHN DEERE"
        }
    End Function

    Private Function DeereRule() As ScanRuleRecord
        Return New ScanRuleRecord With {
            .Id = 89, .PartId = 88, .CustomerId = 6,
            .IsActive = True, .ScanCount = 1
        }
    End Function

    Private Function DeereFields() As List(Of ScanFieldRecord)
        Return New List(Of ScanFieldRecord) From {
            New ScanFieldRecord With {
                .FieldTarget = "volvoSerialNumber",
                .ScanIndex = 0, .PrefixValue = "RE123",
                .FixedLength = 9
            }
        }
    End Function

    Sub Main()
        Test("John Deere: un QR cliente es válido en el preflight", Sub()
            AssertEqual("", PalletReadinessValidator.GetProblem(
                DeerePart(), New PalletConfiguration With {
                    .PartId = 88, .TotalPieces = 20,
                    .Levels = New List(Of Integer) From {20}
                }, DeereRule(), DeereFields(), 6))
        End Sub)
        Test("John Deere: QR cliente sin SSI inventada", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "RE123 123456789", "", DeereRule(), DeereFields(), DeerePart())
            If Not result.Valid Then Throw New Exception(result.Message)
            AssertEqual("", result.InternalSerial)
            AssertEqual("RE123 123456789", result.GeneratedClientCode)
        End Sub)
        Test("John Deere: se rechaza QR con prefijo equivocado", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "WRONG 123456789", "", DeereRule(), DeereFields(), DeerePart())
            If result.Valid Then Throw New Exception("Aceptó prefijo no configurado")
        End Sub)
        Test("Volvo: no se acepta regla exclusiva de cliente", Sub()
            Dim p = Part()
            Dim r = Rule(1)
            Dim fields = DeereFields()
            fields(0).PrefixValue = p.ClientNumber
            AssertContains("primer", PalletReadinessValidator.GetProblem(
                p, Config(), r, fields, 3))
        End Sub)
        Test("Dos escaneos: configuración válida", Sub() AssertEqual("", Problem()))
        Test("Un escaneo: configuración válida", Sub() AssertEqual("", Problem(1)))
        Test("Configuración inactiva", Sub()
            Dim c = Config()
            c.IsActive = False
            AssertContains("activa", PalletReadinessValidator.GetProblem(Part(), c, Rule(), Fields(), 3))
        End Sub)
        Test("Niveles no coinciden con total", Sub()
            Dim c = Config()
            c.TotalPieces = 17
            AssertContains("niveles", PalletReadinessValidator.GetProblem(Part(), c, Rule(), Fields(), 3))
        End Sub)
        Test("Nivel con cero piezas", Sub()
            Dim c = Config()
            c.Levels(1) = 0
            AssertContains("niveles", PalletReadinessValidator.GetProblem(Part(), c, Rule(), Fields(), 3))
        End Sub)
        Test("Modelo de cliente equivocado", Sub()
            AssertContains("cliente", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), Fields(), 4))
        End Sub)
        Test("Regla inactiva", Sub()
            Dim r = Rule()
            r.IsActive = False
            AssertContains("activa", PalletReadinessValidator.GetProblem(Part(), Config(), r, Fields(), 3))
        End Sub)
        Test("Regla de otro modelo", Sub()
            Dim r = Rule()
            r.PartId = 100
            AssertContains("activa", PalletReadinessValidator.GetProblem(Part(), Config(), r, Fields(), 3))
        End Sub)
        Test("Regla de tres escaneos", Sub()
            AssertContains("uno o dos", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(3), Fields(), 3))
        End Sub)
        Test("Falta número del cliente", Sub()
            Dim p = Part()
            p.ClientNumber = ""
            AssertContains("catálogo", PalletReadinessValidator.GetProblem(p, Config(), Rule(1), Fields(1), 3))
        End Sub)
        Test("Falta extracción SSI", Sub()
            Dim ff = New List(Of ScanFieldRecord) From {Field("volvoSerialNumber", 1)}
            AssertContains("primer", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), ff, 3))
        End Sub)
        Test("Falta extracción cliente", Sub()
            AssertContains("segundo", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), Fields(1), 3))
        End Sub)
        Test("Segundo escaneo con índice incorrecto", Sub()
            Dim ff = Fields()
            ff(1).ScanIndex = 0
            AssertContains("segundo", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), ff, 3))
        End Sub)
        Test("Duplicado de campo SSI", Sub()
            Dim ff = Fields()
            ff.Add(Field("frameSN", 0))
            AssertContains("exactamente una", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), ff, 3))
        End Sub)
        Test("Extracción no soportada", Sub()
            Dim ff = Fields()
            ff(0).ExtractionMode = "prefijo_11_opcional"
            AssertContains("compatible", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), ff, 3))
        End Sub)
        Test("Separador personalizado vacío", Sub()
            Dim ff = Fields()
            ff(0).Separator = "custom"
            AssertContains("vacío", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), ff, 3))
        End Sub)
        Test("Prefijo no coincide con catálogo", Sub()
            Dim ff = Fields()
            ff(0).PrefixValue = "99999"
            AssertContains("prefijo", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), ff, 3))
        End Sub)
        Test("Longitud no configurada", Sub()
            Dim ff = Fields()
            ff(0).FixedLength = Nothing
            AssertContains("longitud", PalletReadinessValidator.GetProblem(Part(), Config(), Rule(), ff, 3))
        End Sub)
        Test("Dos escaneos válidos producen la misma serie", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "43306.6 12345678901", "24726240-P02 12345678901", Rule(), Fields(), Part())
            If Not result.Valid Then Throw New Exception(result.Message)
            AssertEqual("12345678901", result.InternalSerial)
            AssertEqual(result.InternalSerial, result.ClientSerial)
        End Sub)
        Test("Dos escaneos con series distintas se rechazan", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "43306.6 12345678901", "24726240-P02 99999999999", Rule(), Fields(), Part())
            If result.Valid Then Throw New Exception("Se aceptaron series distintas")
            AssertContains("Serial mismatch", result.Message)
        End Sub)
        Test("Dos escaneos no aceptan longitud corta", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "43306.6 1234", "24726240-P02 1234", Rule(), Fields(), Part())
            If result.Valid Then Throw New Exception("Se aceptó un número demasiado corto")
        End Sub)
        Test("Dos escaneos no aceptan caracteres no numéricos", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "43306.6 1234567890A", "24726240-P02 1234567890A", Rule(), Fields(), Part())
            If result.Valid Then Throw New Exception("Se aceptó un serial no numérico")
        End Sub)
        Test("Un escaneo genera automáticamente serial de cliente", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "43306.6 12345678901", "", Rule(1), Fields(1), Part())
            If Not result.Valid Then Throw New Exception(result.Message)
            AssertEqual("24726240-P02 12345678901", result.GeneratedClientCode)
        End Sub)
        Test("Un escaneo rechaza SSI con prefijo incorrecto", Sub()
            Dim result = ScanFormatValidator.CheckScans(
                "43304.6 12345678901", "", Rule(1), Fields(1), Part())
            If result.Valid Then Throw New Exception("Se aceptó un prefijo distinto")
        End Sub)
        Test("Parcial no se reabre escaneando código", Sub()
            AssertContains("Reabrir parcial", PalletStatusMessages.ForExisting("P123456", "PARTIAL"))
        End Sub)
        Test("Cancelado requiere corrección autorizada", Sub()
            AssertContains("Corregir modelo vacío", PalletStatusMessages.ForExisting("P123456", "CANCELLED"))
        End Sub)
        Test("Cerrado nunca se reutiliza", Sub()
            AssertContains("reutilizar", PalletStatusMessages.ForExisting("P123456", "CLOSED"))
        End Sub)

        Console.WriteLine("Resultados: " & passed & " aprobados; " & failures & " fallidos.")
        If failures > 0 Then Environment.ExitCode = 1
    End Sub
End Module