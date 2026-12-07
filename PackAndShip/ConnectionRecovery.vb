Imports System.Data
Imports System.IO
Imports System.Linq
Imports System.Text
Imports System.Text.Json
Imports Microsoft.Data.SqlClient

' Exactly one last database operation can be pending at a time.
' We never queue offline pallets or bypass Q-Wall verification.
Public NotInheritable Class PendingPackingOperation
    Public Property Id As String = Guid.NewGuid().ToString("N")
    Public Property Kind As String = ""
    Public Property ContainerId As Integer
    Public Property LevelNumber As Integer
    Public Property Ssi As String = ""
    Public Property Client As String = ""
    Public Property ActorUserId As Integer
    Public Property CreatedUtc As DateTime = DateTime.UtcNow
    Public Property ReviewRequired As Boolean
    ' Only an explicit SQL business rejection proves that this attempt was rolled back.
    Public Property RejectedBySql As Boolean
    Public Property LastError As String = ""
End Class

Public NotInheritable Class ConnectionRecovery
    Private Shared ReadOnly gate As New Object()
    Private Shared ReadOnly folder As String =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SSI", "PackAndShip")
    Private Shared ReadOnly filePath As String = Path.Combine(folder, "pending-operation.json")

    Private Sub New()
    End Sub

    Private Shared Function ReadPending() As PendingPackingOperation
        If Not File.Exists(filePath) Then Return Nothing
        Dim result = JsonSerializer.Deserialize(Of PendingPackingOperation)(
            File.ReadAllText(filePath, Encoding.UTF8))
        If result Is Nothing OrElse String.IsNullOrWhiteSpace(result.Id) OrElse
           result.ContainerId <= 0 OrElse result.ActorUserId <= 0 OrElse
           Not (result.Kind = "ADD_PIECE" OrElse result.Kind = "CLOSE_LEVEL" OrElse
                result.Kind = "CLOSE_PALLET" OrElse result.Kind = "CLOSE_PARTIAL" OrElse
                result.Kind = "CANCEL_EMPTY") Then
            Throw New InvalidDataException("Pending database operation is corrupt. Do not remove it; contact IT.")
        End If
        Return result
    End Function

    Private Shared Sub SavePending(value As PendingPackingOperation)
        Directory.CreateDirectory(folder)
        Dim tmp = filePath & ".tmp"
        Dim bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))
        Using stream As New FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)
            stream.Write(bytes, 0, bytes.Length)
            stream.Flush(True)
        End Using
        If File.Exists(filePath) Then
            File.Replace(tmp, filePath, Nothing)
        Else
            File.Move(tmp, filePath)
        End If
    End Sub

    Public Shared Function Pending() As PendingPackingOperation
        SyncLock gate
            Return ReadPending()
        End SyncLock
    End Function

    Public Shared Sub SaveBeforeSend(kind As String, container As Integer, level As Integer,
                                     ssi As String, client As String, actor As Integer)
        SyncLock gate
            If ReadPending() IsNot Nothing Then
                Throw New InvalidOperationException(
                    "A previous SQL operation is pending. Wait for reconnection and review its result.")
            End If
            SavePending(New PendingPackingOperation With {
                .Kind = kind, .ContainerId = container, .LevelNumber = level,
                .Ssi = If(ssi, ""), .Client = If(client, ""), .ActorUserId = actor
            })
        End SyncLock
    End Sub

    Public Shared Sub MarkDelivered()
        SyncLock gate
            If File.Exists(filePath) Then File.Delete(filePath)
        End SyncLock
    End Sub

    Public Shared Sub FlagReview(message As String)
        SyncLock gate
            Dim p = ReadPending()
            If p Is Nothing Then Return
            p.ReviewRequired = True
            p.LastError = message
            SavePending(p)
        End SyncLock
    End Sub

    Public Shared Sub MarkBusinessRejected(message As String)
        SyncLock gate
            Dim p = ReadPending()
            If p Is Nothing Then Return
            p.ReviewRequired = True
            p.RejectedBySql = True
            p.LastError = message
            SavePending(p)
        End SyncLock
    End Sub

    ' CCS is authoritative. Never replay a manufacturing write automatically after
    ' an unknown acknowledgement: the piece could have moved, been removed, or
    ' required fresh Q-Wall/physical confirmation. Reconcile read-only instead.
    Public Shared Function CheckAndRecover() As String
        SyncLock gate
            Dim p = ReadPending()
            ' A successful connection must be established even with no pending intent.
            Using cn = PackAndShipData.CreateConnection()
                If p Is Nothing Then Return "CONNECTED"

                Dim actual = PaSPackingData.ReadContainer(p.ContainerId)
                If actual Is Nothing Then
                    FlagReview("El pallet original ya no existe en CCS.")
                    Return "REVIEW REQUIRED: pallet missing"
                End If

                If IsPendingCommitted(p, actual) Then
                    MarkDelivered()
                    Return "RECOVERED: CCS confirmó " & p.Kind & " en " & actual.Code
                End If

                If p.ReviewRequired Then
                    Return "REVIEW REQUIRED: " & p.LastError
                End If

                ' Absence from the current view does not prove a failed write.
                ' Never silently clear intent or use a different user's session.
                FlagReview("CCS no confirma la operación " & p.Kind &
                           ". No se repetirá automáticamente; solicita revisión.")
                Return "REVIEW REQUIRED: operation not confirmed in CCS"
            End Using
        End SyncLock
    End Function

    Public Shared Function DescribePending() As String
        SyncLock gate
            Dim p = ReadPending()
            If p Is Nothing Then Return "No pending SQL operation."
            Dim detail = "Pending SQL operation: " & p.Kind &
                Environment.NewLine & "Container ID: " & p.ContainerId &
                If(p.LevelNumber > 0, Environment.NewLine & "Level: " & p.LevelNumber, "")
            If p.Kind = "ADD_PIECE" Then
                detail &= Environment.NewLine & "SSI: " & p.Ssi
            End If
            If p.ReviewRequired Then
                detail &= Environment.NewLine & "Review reason: " & p.LastError
                If Not p.RejectedBySql Then
                    detail &= Environment.NewLine &
                        "La operación NO puede descartarse: no hay rechazo transaccional confirmado."
                End If
            End If
            Return detail
        End SyncLock
    End Function

    Private Shared Function IsPendingCommitted(p As PendingPackingOperation,
                                               state As PaSPackedContainer) As Boolean
        If state Is Nothing Then Return False
        ' Timestamps are server UTC and the intent is local UTC. A skewed clock
        ' can cause a false negative (manual review), never an unsafe replay.
        Dim oldest = p.CreatedUtc.AddMinutes(-5)
        Select Case p.Kind
            Case "ADD_PIECE"
                Return state.Pieces.Any(Function(x) x.LevelNumber = p.LevelNumber AndAlso
                    x.ScannedByUserId = p.ActorUserId AndAlso x.ScannedAt >= oldest AndAlso
                    String.Equals(x.SsiCode, p.Ssi, StringComparison.Ordinal) AndAlso
                    String.Equals(x.ClientCode, p.Client, StringComparison.Ordinal))
            Case "CLOSE_LEVEL"
                Return state.Levels.Any(Function(x) x.LevelNumber = p.LevelNumber AndAlso
                    x.Status = "CLOSED" AndAlso x.ClosedByUserId.HasValue AndAlso
                    x.ClosedByUserId.Value = p.ActorUserId AndAlso x.ClosedAt.HasValue AndAlso
                    x.ClosedAt.Value >= oldest)
            Case "CLOSE_PALLET"
                Return state.Status = "CLOSED" AndAlso state.ClosedByUserId.HasValue AndAlso
                    state.ClosedByUserId.Value = p.ActorUserId AndAlso state.ClosedAt.HasValue AndAlso
                    state.ClosedAt.Value >= oldest
            Case "CLOSE_PARTIAL", "CANCEL_EMPTY"
                ' Legacy local intents lack the request ID that proves approval
                ' completion; status alone does not identify this action.
                Return False
        End Select
        Return False
    End Function

    ' Explicit dismissal is only allowed for a SQL-rejected operation, after
    ' a fresh server-side read proves it did not commit. Never discard an
    ' ambiguous timeout or any operation while CCS is unavailable.
    Public Shared Sub DismissRejectedAfterCheck()
        SyncLock gate
            Dim p = ReadPending()
            If p Is Nothing Then Return
            If Not p.ReviewRequired OrElse Not p.RejectedBySql Then
                Throw New InvalidOperationException(
                    "No se puede descartar una operación ambigua. Solo un rechazo SQL explícito permite liberarla.")
            End If
            Using cn = PackAndShipData.CreateConnection()
                Dim state = PaSPackingData.ReadContainer(p.ContainerId)
                If state Is Nothing Then
                    Throw New InvalidOperationException("El pallet ya no existe en CCS. Solicita revisión de TI.")
                End If
                If IsPendingCommitted(p, state) Then
                    MarkDelivered()
                    Return
                End If
                ' SQL reported a rolled-back business error; this is not a timeout.
                MarkDelivered()
            End Using
        End SyncLock
    End Sub

End Class
