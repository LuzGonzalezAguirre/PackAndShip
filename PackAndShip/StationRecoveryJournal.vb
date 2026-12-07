Imports System.IO
Imports System.Text

' Local technical events only. Does not store passwords, scan payloads,
' SQL connection strings or Q-Wall inspection data.
' Authoritative manufacturing and authorization audit remains in CCS.
Public NotInheritable Class StationRecoveryJournal
    Private Shared ReadOnly gate As New Object()
    Private Shared ReadOnly folder As String =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SSI", "PackAndShip")
    Private Shared ReadOnly filePath As String =
        Path.Combine(folder, "station-recovery.log")
    Private Const MaximumLength As Long = 1048576L

    Private Sub New()
    End Sub

    Public Shared Sub Record(action As String, palletCode As String, containerId As Integer)
        If String.IsNullOrWhiteSpace(action) Then Return
        ' Failures to log a local technical event may not override CCS state.
        Try
            SyncLock gate
                Directory.CreateDirectory(folder)
                If File.Exists(filePath) AndAlso
                   New FileInfo(filePath).Length >= MaximumLength Then
                    Dim backup = filePath & ".1"
                    If File.Exists(backup) Then File.Delete(backup)
                    File.Move(filePath, backup)
                End If
                Dim code = If(palletCode, "").Trim().ToUpperInvariant()
                Dim line = DateTime.UtcNow.ToString("o") & vbTab &
                    action.Replace(vbTab, " ") & vbTab &
                    code.Replace(vbTab, " ") & vbTab &
                    containerId.ToString(Globalization.CultureInfo.InvariantCulture) & vbTab &
                    SessionContext.UserId.ToString(Globalization.CultureInfo.InvariantCulture) &
                    Environment.NewLine
                Using fs As New FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.Read)
                    Dim bytes = Encoding.UTF8.GetBytes(line)
                    fs.Write(bytes, 0, bytes.Length)
                    fs.Flush(True)
                End Using
            End SyncLock
        Catch ex As Exception
            System.Diagnostics.Debug.WriteLine(
                "[PackAndShip] No se pudo escribir el log técnico de recuperación: " &
                ex.GetType().Name)
        End Try
    End Sub
End Class
