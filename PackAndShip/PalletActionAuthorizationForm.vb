Imports System.Data
Imports System.Drawing
Imports System.Windows.Forms

' Controles y dimensiones definidos en PalletActionAuthorizationForm.Designer.vb.
Public Partial Class PalletActionAuthorizationForm
    Inherits Form

    Private ReadOnly containerId As Integer
    Private ReadOnly actionKind As String
    Private ReadOnly targetPartId As Integer
    Private requestId As Long
    Private completed As Boolean
    Private approvalInProgress As Boolean

    Public Sub New()
        InitializeComponent()
    End Sub

    Public Sub New(container As PaSPackedContainer, cancelEmpty As Boolean)
        Me.New(container, If(cancelEmpty, "CANCEL_EMPTY", "CLOSE_PARTIAL"))
    End Sub

    Public Sub New(container As PaSPackedContainer, kind As String,
                   Optional newPartId As Integer = 0, Optional newPartLabel As String = "")
        Me.New()
        containerId = container.Id
        actionKind = kind
        targetPartId = newPartId
        Select Case kind
            Case "CANCEL_EMPTY"
                titleLabel.Text = "CANCELAR PALLET VACÍO"
            Case "CLOSE_PARTIAL"
                titleLabel.Text = "CERRAR PALLET PARCIAL"
            Case "REOPEN_PARTIAL"
                titleLabel.Text = "REABRIR PALLET PARCIAL"
            Case "CORRECT_EMPTY_MODEL"
                If newPartId <= 0 Then Throw New ArgumentException("Selecciona el modelo correcto.")
                titleLabel.Text = "CORREGIR MODELO DE PALLET VACÍO"
            Case Else
                Throw New ArgumentException("Acción de pallet desconocida.", NameOf(kind))
        End Select
        palletLabel.Text = "CONTENEDOR " & container.Code & "  |  " &
            container.PieceTotal & " / " & container.RequiredTotal & " piezas" &
            If(kind = "CORRECT_EMPTY_MODEL", "  |  Nuevo modelo: " & newPartLabel, "")
        AddHandler startButton.Click, AddressOf StartRequest
        AddHandler approveButton.Click, AddressOf ApproveRequest
        AddHandler barcodeInput.KeyDown, AddressOf BarcodeEnter
        AddHandler passwordInput.KeyDown, AddressOf PasswordEnter
        ' Solo el Enter del campo contraseña autoriza; el del gafete cambia el foco.
        Me.AcceptButton = Nothing
        AddHandler completeButton.Click, AddressOf CompleteRequest
        AddHandler refreshButton.Click, Sub() RefreshApprovals()
        AddHandler Shown, Sub()
                              RestoreRequest()
                              If Not IsDisposed Then
                                  If requestId > 0 Then
                                      barcodeInput.Focus()
                                  Else
                                      reasonInput.Focus()
                                  End If
                              End If
                          End Sub
    End Sub

    Private Sub RestoreRequest()
        Try
            Dim previous = PalletActionAuthorizationData.GetPending(containerId, actionKind)
            If previous Is Nothing Then Return
            If Convert.ToInt32(previous("requested_by_user_id")) <> SessionContext.UserId Then
                Throw New UnauthorizedAccessException(
                    "Existe una solicitud iniciada por otro operador. Solicita su revisión.")
            End If
            If actionKind = "CORRECT_EMPTY_MODEL" AndAlso
               (previous.IsNull("target_pn_id") OrElse
                Convert.ToInt32(previous("target_pn_id")) <> targetPartId) Then
                Throw New InvalidOperationException(
                    "Hay una corrección pendiente para otro modelo; termina esa solicitud primero.")
            End If
            requestId = Convert.ToInt64(previous("request_id"))
            reasonInput.Text = Convert.ToString(previous("reason"))
            reasonInput.ReadOnly = True
            startButton.Enabled = False
            RefreshApprovals()
        Catch ex As Exception
            MessageBox.Show(ex.Message, "Solicitud pendiente",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning)
            startButton.Enabled = False
        End Try
    End Sub

    Private Sub StartRequest(sender As Object, e As EventArgs)
        Try
            If reasonInput.Text.Trim().Length < 10 Then
                Throw New ArgumentException("El motivo debe tener al menos 10 caracteres.")
            End If
            requestId = PalletActionAuthorizationData.BeginAction(
                containerId, actionKind, reasonInput.Text, targetPartId)
            reasonInput.ReadOnly = True
            startButton.Enabled = False
            RefreshApprovals()
        Catch ex As Exception
            MessageBox.Show(ex.Message, "No se pudo iniciar la autorización",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try
    End Sub

    Private Sub RefreshApprovals()
        If requestId <= 0 OrElse completed Then Return
        Try
            If PalletActionAuthorizationData.ConfirmCompleted(
                requestId, containerId, actionKind, targetPartId) Then
                CompleteConfirmed("AUTH_ACTION_CONFIRMED_AFTER_REFRESH")
                Return
            End If
            Dim rows = PalletActionAuthorizationData.ReadApprovals(requestId)
            approvalsGrid.DataSource = rows
            If approvalsGrid.Columns.Contains("DepartmentId") Then
                approvalsGrid.Columns("DepartmentId").Visible = False
            End If
            Dim pendingRows = rows.Select("Estado = 'PENDIENTE'")
            Dim choices As New DataTable()
            choices.Columns.Add("DepartmentId", GetType(Integer))
            choices.Columns.Add("Departamento", GetType(String))
            For Each row As DataRow In pendingRows
                choices.Rows.Add(Convert.ToInt32(row("DepartmentId")),
                                 Convert.ToString(row("Departamento")))
            Next
            departmentPicker.DataSource = Nothing
            departmentPicker.DisplayMember = "Departamento"
            departmentPicker.ValueMember = "DepartmentId"
            departmentPicker.DataSource = choices
            approveButton.Enabled = choices.Rows.Count > 0
            completeButton.Enabled = rows.Rows.Count > 0 AndAlso pendingRows.Length = 0
            progressLabel.Text = If(rows.Rows.Count = 0,
                "Sin departamentos configurados; solicitud bloqueada.",
                "Aprobaciones: " & (rows.Rows.Count - pendingRows.Length) &
                " / " & rows.Rows.Count)
            progressLabel.ForeColor = If(completeButton.Enabled, Color.DarkGreen, Color.DarkRed)
        Catch ex As Exception
            completeButton.Enabled = False
            approveButton.Enabled = False
            progressLabel.Text = "Sin confirmación de CCS. Operación bloqueada."
            MessageBox.Show(ex.Message, "Error al consultar aprobaciones",
                            MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Sub BarcodeEnter(sender As Object, e As KeyEventArgs)
        If e.KeyCode <> Keys.Enter Then Return
        e.SuppressKeyPress = True
        e.Handled = True
        If Not barcodeInput.Enabled OrElse String.IsNullOrWhiteSpace(barcodeInput.Text) Then Return
        passwordInput.Focus()
    End Sub

    Private Sub PasswordEnter(sender As Object, e As KeyEventArgs)
        If e.KeyCode <> Keys.Enter Then Return
        e.SuppressKeyPress = True
        e.Handled = True
        If Not passwordInput.Enabled OrElse String.IsNullOrWhiteSpace(passwordInput.Text) Then Return
        If approveButton.Enabled AndAlso Not approvalInProgress Then approveButton.PerformClick()
    End Sub

    Private Sub ApproveRequest(sender As Object, e As EventArgs)
        If approvalInProgress OrElse Not approveButton.Enabled OrElse
           requestId <= 0 OrElse departmentPicker.SelectedValue Is Nothing Then Return
        If String.IsNullOrWhiteSpace(barcodeInput.Text) OrElse
           String.IsNullOrWhiteSpace(passwordInput.Text) Then
            passwordInput.Focus()
            Return
        End If
        approvalInProgress = True
        approveButton.Enabled = False
        Try
            PalletActionAuthorizationData.Approve(
                requestId, Convert.ToInt32(departmentPicker.SelectedValue),
                barcodeInput.Text, passwordInput.Text)
            barcodeInput.Clear()
            passwordInput.Clear()
            RefreshApprovals()
            If Not IsDisposed Then barcodeInput.Focus()
        Catch ex As Exception
            passwordInput.Clear()
            approveButton.Enabled = True
            MessageBox.Show(ex.Message, "Autorización denegada",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning)
            If Not IsDisposed Then passwordInput.Focus()
        Finally
            approvalInProgress = False
        End Try
    End Sub

    Private Sub CompleteConfirmed(journalEvent As String)
        StationRecoveryJournal.Record(journalEvent & "_" & actionKind, "", containerId)
        completed = True
        DialogResult = DialogResult.OK
        Close()
    End Sub

    Private Sub CompleteRequest(sender As Object, e As EventArgs)
        If Not completeButton.Enabled OrElse requestId <= 0 Then Return
        If MessageBox.Show(
            If(actionKind = "CANCEL_EMPTY",
                "¿Cancelar definitivamente este contenedor vacío?",
               If(actionKind = "CLOSE_PARTIAL",
                "¿Cerrar definitivamente este pallet como PARCIAL?",
               If(actionKind = "REOPEN_PARTIAL",
                "¿Reabrir este pallet parcial para completar más piezas?",
                "¿Cambiar el modelo del pallet vacío y reabrirlo?"))) &
            Environment.NewLine & "La operación quedará registrada en auditoría.",
            "Confirmar operación de pallet",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then Return
        completeButton.Enabled = False
        Try
            ' SQL verifica las aprobaciones de nuevo, en la transacción final.
            PalletActionAuthorizationData.Complete(requestId, actionKind)
            CompleteConfirmed("AUTH_ACTION_COMPLETED")
        Catch ex As Exception
            Try
                If PalletActionAuthorizationData.ConfirmCompleted(
                    requestId, containerId, actionKind, targetPartId) Then
                    CompleteConfirmed("AUTH_ACTION_COMMIT_RECOVERED")
                    Return
                End If
                ' Pending in CCS: the execution was not completed. This still
                ' requires explicit action from the operator after rechecking.
                MessageBox.Show(
                    "CCS confirma que la solicitud sigue PENDIENTE. " &
                    "No se ejecutará otra vez automáticamente." & Environment.NewLine & ex.Message,
                    "Acción no completada", MessageBoxButtons.OK, MessageBoxIcon.Warning)
                RefreshApprovals()
            Catch checkError As Exception
                completeButton.Enabled = False
                MessageBox.Show(
                    "No fue posible verificar si CCS completó la operación. " &
                    "NO vuelvas a ejecutarla sin consultar la solicitud. " &
                    "Usa Actualizar aprobaciones cuando CCS esté disponible." &
                    Environment.NewLine & checkError.Message,
                    "Resultado SQL desconocido", MessageBoxButtons.OK, MessageBoxIcon.Error)
            End Try
        End Try
    End Sub
End Class
