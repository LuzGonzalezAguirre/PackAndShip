Imports System.Drawing
Imports System.Linq
Imports System.Windows.Forms

' Visual controls and positions are defined in PalletScannerView.Designer.vb.
' This file contains only scan, database, validation and navigation logic.
Public Partial Class PalletScannerView
    Inherits UserControl

    Private ReadOnly navy As Color = PaSTheme.Navy
    Private activeContainer As PaSPackedContainer
    Private verifiedSsi As String = ""
    Private verifiedClient As String = ""
    Private verifiedScanInput As String = ""
    Private ReadOnly clockTimer As New Timer With {.Interval = 1000}
    Private parts As New List(Of PaSPart)()
    Private selectedConfiguration As PalletConfiguration
    Private selectedRule As ScanRuleRecord
    Private selectedFields As New List(Of ScanFieldRecord)()
    Private modelReadinessProblem As String = "Selecciona un modelo."
    Private palletFormat As PalletIdSettings
    Private autoConfirmVisible As Boolean
    Private autoScanBusy As Boolean
    Private autoOpenBusy As Boolean
    Private rejectionStorageFailed As Boolean
    ' Fail closed until CCS has been contacted and the station reconciled.
    Private ccsAvailable As Boolean

    ' Copia visual de las piezas confirmadas en CCS. Nunca modifica el pallet.
    Private scanTable As New System.Data.DataTable()
    Private displayedContainerId As Integer
    Private scannerLayoutBusy As Boolean
    Private ReadOnly compactCounterFont As New Font("Segoe UI", 32.0F, FontStyle.Bold)
    Private ReadOnly mediumCounterFont As New Font("Segoe UI", 40.0F, FontStyle.Bold)
    Private ReadOnly largeCounterFont As New Font("Segoe UI", 48.0F, FontStyle.Bold)

    ' These hidden state guards preserve the existing SQL write workflow.
    ' They are not visual controls and do not need Designer positions.
    Private ReadOnly openButton As New Button()
    Private ReadOnly verifyButton As New Button()
    Private ReadOnly recordButton As New Button()
    Private ReadOnly levelButton As New Button()
    Private ReadOnly closePallet As New Button()
    ' State-only controls, not placed on the UserControl surface.
    Private ReadOnly partialButton As New Button()
    Private ReadOnly cancelEmptyButton As New Button()
    Private ReadOnly pendingButton As New Button()

    Public Sub New()
        InitializeComponent()
        BindScannerEvents()
        LayoutScannerSurface()
        AddHandler clockTimer.Tick, Sub() clockValue.Text = DateTime.Now.ToString("dd/MM/yyyy  HH:mm:ss")
        AddHandler Disposed, Sub() clockTimer.Stop()
        clockTimer.Start()
    End Sub

    ' Compatibilidad con eventos Click creados por Visual Studio Designer.
    ' Esta etiqueta es informativa y no debe ejecutar operaciones SQL.
    Private Sub lblPalletPiecesCaption_Click(sender As Object, e As EventArgs) Handles lblPalletPiecesCaption.Click
    End Sub

    Public Sub SetCcsAvailability(available As Boolean)
        If ccsAvailable = available Then Return
        ccsAvailable = available
        If Not available Then
            ResetVerification()
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "Sin confirmación de CCS: escaneo y cierre bloqueados."
        End If
        UpdatePackingButtons()
    End Sub

    Private Shared Function SameServerState(a As PaSPackedContainer,
                                            b As PaSPackedContainer) As Boolean
        If a Is Nothing OrElse b Is Nothing Then Return False
        If a.Id <> b.Id OrElse a.PartId <> b.PartId OrElse a.Status <> b.Status OrElse
           a.PieceTotal <> b.PieceTotal OrElse a.RequiredTotal <> b.RequiredTotal OrElse
           a.Levels.Count <> b.Levels.Count OrElse a.Pieces.Count <> b.Pieces.Count Then Return False
        For Each level In a.Levels
            Dim current = b.Levels.FirstOrDefault(Function(x) x.LevelNumber = level.LevelNumber)
            If current Is Nothing OrElse current.Status <> level.Status OrElse
               current.ScannedPieces <> level.ScannedPieces OrElse
               current.RequiredPieces <> level.RequiredPieces Then Return False
        Next
        Return a.Pieces.All(Function(p) b.Pieces.Any(
            Function(x) x.ProductId = p.ProductId AndAlso x.LevelNumber = p.LevelNumber))
    End Function

    ' Only called on UI thread after an actual successful CCS connection.
    ' Never release local locks if a durable write or rejection is still pending.
    Public Function SynchronizeStationWithCcs() As String
        If ConnectionRecovery.Pending() IsNot Nothing Then
            Return "REVIEW REQUIRED: operación SQL pendiente"
        End If
        If ScanRejectionHold.Pending() IsNot Nothing Then
            Return "REVIEW REQUIRED: rechazo local sin conciliar"
        End If
        Dim lockedCode = StationSettings.ReadLockedPallet()
        Dim server As PaSPackedContainer = Nothing
        If lockedCode <> "" Then
            server = PaSPackingData.FindContainer(lockedCode)
        ElseIf activeContainer IsNot Nothing Then
            server = PaSPackingData.ReadContainer(activeContainer.Id)
        End If

        If server Is Nothing Then
            If lockedCode <> "" Then
                StationSettings.UnlockPallet(lockedCode)
                StationRecoveryJournal.Record("LOCK_RELEASED_MISSING", lockedCode, 0)
            End If
            If activeContainer IsNot Nothing Then
                ResetAfterPalletClosed(activeContainer.Code)
            Else
                UpdateScannerAvailability()
            End If
            Return If(lockedCode = "", "SYNC_OK: sin pallet activo",
                      "SYNC_OK: pallet eliminado en CCS; bloqueo local liberado")
        End If

        If server.Status <> "OPEN" Then
            If lockedCode <> "" Then
                StationSettings.UnlockPallet(lockedCode)
                StationRecoveryJournal.Record("LOCK_RELEASED_TERMINAL", server.Code, server.Id)
            End If
            If activeContainer IsNot Nothing AndAlso
               String.Equals(activeContainer.Code, server.Code,
                             StringComparison.OrdinalIgnoreCase) Then
                ResetAfterPalletClosed(server.Code)
            Else
                activeContainer = Nothing
                UpdateScannerAvailability()
            End If
            Return "SYNC_OK: " & server.Code & " está " & EstadoPalletVisible(server.Status)
        End If

        Dim part = parts.FirstOrDefault(Function(x) x.Id = server.PartId)
        If part Is Nothing Then
            SetCcsAvailability(False)
            Return "REVIEW REQUIRED: pallet OPEN pertenece a otro cliente/modelo"
        End If

        If activeContainer IsNot Nothing AndAlso activeContainer.Id <> server.Id Then
            SetCcsAvailability(False)
            Return "REVIEW REQUIRED: pallet local y bloqueo CCS diferentes"
        End If
        If lockedCode = "" Then
            StationSettings.LockPallet(server.Code)
            StationRecoveryJournal.Record("LOCK_RESTORED", server.Code, server.Id)
        End If
        Dim changed = Not SameServerState(activeContainer, server) OrElse
                      Not Object.ReferenceEquals(partPicker.SelectedItem, part)
        If changed Then
            ResetVerification()
            firstQr.Clear()
            secondQr.Clear()
            If Not Object.ReferenceEquals(partPicker.SelectedItem, part) Then
                partPicker.SelectedItem = part
            End If
            activeContainer = server
            containerInput.Text = server.Code
            RefreshContainer()
            StationRecoveryJournal.Record("PALLET_RESYNCHRONIZED", server.Code, server.Id)
        End If
        Return If(changed, "SYNC_OK: pallet " & server.Code & " actualizado desde CCS",
                  "SYNC_OK: pallet " & server.Code & " confirmado")
    End Function

    Public ReadOnly Property CanClosePartial As Boolean
        Get
            Return partialButton.Enabled
        End Get
    End Property

    Public ReadOnly Property CanCancelEmpty As Boolean
        Get
            Return cancelEmptyButton.Enabled
        End Get
    End Property

    Public ReadOnly Property HasPendingSqlAction As Boolean
        Get
            Return ConnectionRecovery.Pending() IsNot Nothing OrElse
                   ScanRejectionHold.Pending() IsNot Nothing
        End Get
    End Property

    Public Sub RequestPartialPallet()
        If Not partialButton.Enabled Then
            MessageBox.Show("El cierre parcial requiere un pallet ABIERTO con al menos una pieza y menos del total configurado.",
                            "Pallet parcial", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        ClosePartialPallet(Me, EventArgs.Empty)
    End Sub

    Public Sub RequestCancelEmptyPallet()
        If Not cancelEmptyButton.Enabled Then
            MessageBox.Show("Solo se puede cancelar un pallet ABIERTO sin piezas ni niveles cerrados.",
                            "Cancelar pallet vacío", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        CancelEmptyPallet(Me, EventArgs.Empty)
    End Sub

    Public Sub RequestPendingSqlReview()
        Try
            If ConnectionRecovery.Pending() IsNot Nothing Then
                ReviewPendingSql(Me, EventArgs.Empty)
            ElseIf ScanRejectionHold.Pending() IsNot Nothing Then
                ReviewPendingRejection()
            Else
                Dim result = ConnectionRecovery.CheckAndRecover()
                Dim synchronized = If(result.StartsWith("REVIEW REQUIRED"),
                    result, SynchronizeStationWithCcs())
                Dim ready = synchronized.StartsWith("SYNC_OK")
                SetCcsAvailability(ready)
                scanStatus.Text = synchronized
                scanStatus.ForeColor = If(ready, Color.DarkGreen, Color.DarkRed)
            End If
        Catch ex As Exception
            SetCcsAvailability(False)
            MessageBox.Show("No fue posible conciliar la estación con CCS: " & ex.Message,
                            "Revisión SQL", MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Sub ReviewPendingRejection()
        Dim hold = ScanRejectionHold.Pending()
        If hold Is Nothing Then Return

        ' A response may have been lost after committing the original token.
        If RejectionAuthorizationData.HasRegisteredEvent(hold.ContainerId, hold.EventToken) Then
            ScanRejectionHold.ClearIfRegistered(hold.ContainerId)
            StationRecoveryJournal.Record("REJECTION_EVENT_CONFIRMED", "", hold.ContainerId)
        Else
            If hold.ActorUserId <= 0 OrElse hold.ActorUserId <> SessionContext.UserId Then
                Throw New InvalidOperationException(
                    "Este rechazo fue generado por otra sesión o versión anterior. " &
                    "No se reenviará con un usuario diferente. Solicita revisión de TI.")
            End If
            If MessageBox.Show(
                "CCS no registra todavía el evento de rechazo guardado en esta estación." &
                Environment.NewLine & "¿Registrar ahora el MISMO evento con su folio único?" &
                Environment.NewLine & "No se empacará ninguna pieza.",
                "Conciliar rechazo pendiente",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) <> DialogResult.Yes Then Return
            Dim info = RejectionAuthorizationData.Register(
                hold.ContainerId, hold.RejectionType, hold.SsiCode, hold.ClientCode,
                hold.Reason, hold.EventToken)
            If info Is Nothing OrElse Not RejectionAuthorizationData.HasRegisteredEvent(
                hold.ContainerId, hold.EventToken) Then
                Throw New InvalidOperationException("CCS no confirmó el evento de rechazo.")
            End If
            ScanRejectionHold.ClearIfRegistered(hold.ContainerId)
            StationRecoveryJournal.Record("REJECTION_EVENT_REGISTERED", "", hold.ContainerId)
        End If

        Dim result = SynchronizeStationWithCcs()
        SetCcsAvailability(result.StartsWith("SYNC_OK"))
        scanStatus.Text = "Rechazo local conciliado. " & result
        MessageBox.Show(
            "El rechazo quedó registrado en CCS. Verifica sus autorizaciones " &
            "antes de intentar escanear una pieza nueva.",
            "Rechazo conciliado", MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    Private Sub BindScannerEvents()
        AddHandler openButton.Click, AddressOf OpenOrLoadContainer
        AddHandler verifyButton.Click, Sub() VerifyQrFormat()
        AddHandler recordButton.Click, AddressOf RecordPiece
        AddHandler levelButton.Click, AddressOf CloseLevel
        AddHandler closePallet.Click, AddressOf CompletePallet
        AddHandler confirmAgain.Click, Sub() PromptCompletedLevel()
        AddHandler partPicker.SelectedIndexChanged, AddressOf PartChanged
        AddHandler containerInput.KeyDown, AddressOf ContainerEnter
        AddHandler firstQr.KeyDown, AddressOf FirstLabelEnter
        AddHandler secondQr.KeyDown, AddressOf SecondLabelEnter
        AddHandler containerInput.TextChanged, Sub()
                                                   If activeContainer IsNot Nothing AndAlso
                                                      activeContainer.Status <> "OPEN" AndAlso
                                                      Not String.Equals(activeContainer.Code, containerInput.Text.Trim(),
                                                                        StringComparison.OrdinalIgnoreCase) Then
                                                       activeContainer = Nothing
                                                   End If
                                                   ResetVerification()
                                                   UpdateScannerAvailability()
                                               End Sub
        AddHandler firstQr.TextChanged, Sub()
                                            ResetVerification()
                                            If selectedRule IsNot Nothing AndAlso selectedRule.ScanCount = 1 Then
                                                secondQr.Clear()
                                            End If
                                        End Sub
        AddHandler secondQr.TextChanged, Sub() ResetVerification()
        AddHandler serialSearch.TextChanged, Sub() ApplySerialFilter()
        AddHandler clearSerialSearch.Click, Sub()
                                                serialSearch.Clear()
                                                FocusScannerInput()
                                            End Sub
        AddHandler serialSearch.KeyDown, Sub(sender, e)
                                            If e.KeyCode <> Keys.Enter Then Return
                                            e.SuppressKeyPress = True
                                            e.Handled = True
                                            FocusScannerInput()
                                        End Sub
        AddHandler mainLayout.Resize, Sub() LayoutScannerSurface()
        AddHandler Me.Load, Sub() LayoutScannerSurface()
    End Sub

    Private Sub ContainerEnter(sender As Object, e As KeyEventArgs)
        If e.KeyCode <> Keys.Enter Then Return
        e.SuppressKeyPress = True
        If autoOpenBusy OrElse activeContainer IsNot Nothing AndAlso
           activeContainer.Status = "OPEN" Then Return
        If Not openButton.Enabled Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "Selecciona un modelo configurado o resuelve la operación SQL pendiente."
            Return
        End If
        autoOpenBusy = True
        Try
            OpenOrLoadContainer(sender, EventArgs.Empty)
            If activeContainer IsNot Nothing AndAlso activeContainer.Status = "OPEN" Then
                scanStatus.Text = "Contenedor listo. Escanea la serie SSI."
                firstQr.Focus()
            End If
        Finally
            autoOpenBusy = False
        End Try
    End Sub

    Private Sub FirstLabelEnter(sender As Object, e As KeyEventArgs)
        If e.KeyCode <> Keys.Enter Then Return
        e.SuppressKeyPress = True
        If autoScanBusy Then Return
        If Not RejectionAllowsScan() Then Return
        If selectedRule IsNot Nothing AndAlso selectedRule.ScanCount = 1 Then
            VerifyAndRecord()
        Else
            secondQr.Focus()
        End If
    End Sub

    Private Sub SecondLabelEnter(sender As Object, e As KeyEventArgs)
        If e.KeyCode <> Keys.Enter Then Return
        e.SuppressKeyPress = True
        VerifyAndRecord()
    End Sub

    ' La liberacion siempre se comprueba en CCS, nunca solo en memoria local.
    Private Function RejectionAllowsScan() As Boolean
        If Not ccsAvailable Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "Escaneo detenido hasta confirmar conexión con CCS."
            Return False
        End If
        If rejectionStorageFailed Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "ESTACIÓN DETENIDA: no se pudo registrar el rechazo local. Solicita TI."
            Return False
        End If
        Try
            Dim localHold = ScanRejectionHold.Pending()
            If localHold IsNot Nothing Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "Rechazo local pendiente. Presiona el estado CCS para conciliarlo."
                Return False
            End If
            If activeContainer Is Nothing OrElse activeContainer.Status <> "OPEN" Then Return True
            Dim blocked = RejectionAuthorizationData.Pending(activeContainer.Id)
            If blocked Is Nothing Then Return True
            ResetVerification()
            Using dialog As New ScanRejectionForm(blocked, activeContainer.Code)
                dialog.ShowDialog(FindForm())
            End Using
            Dim stillBlocked = RejectionAuthorizationData.Pending(activeContainer.Id)
            If stillBlocked IsNot Nothing Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "ESCANEO BLOQUEADO: faltan aprobaciones del rechazo."
                Return False
            End If
            firstQr.Clear()
            secondQr.Clear()
            scanStatus.ForeColor = Color.DarkGreen
            scanStatus.Text = "Rechazo autorizado. Retira la pieza rechazada y escanea otra pieza válida."
            Return False  ' Nunca registrar automaticamente la pieza rechazada.
        Catch ex As Exception
            ResetVerification()
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "Sin confirmación de autorizaciones en CCS: " & ex.Message
            MessageBox.Show(ex.Message, "Escáner detenido: autorización no verificable",
                            MessageBoxButtons.OK, MessageBoxIcon.Error)
            Return False
        End Try
    End Function

    Private Sub RejectPiece(kind As String, detail As String,
                            Optional resolvedSsi As String = Nothing,
                            Optional resolvedClient As String = Nothing)
        ResetVerification()
        scanStatus.ForeColor = Color.DarkRed
        scanStatus.Text = "RECHAZADO: " & detail
        If activeContainer Is Nothing OrElse activeContainer.Status <> "OPEN" Then
            MessageBox.Show(detail, "PIEZA RECHAZADA", MessageBoxButtons.OK, MessageBoxIcon.Stop)
            Return
        End If
        Try
            ' Guardar primero el incidente en disco para no perderlo si CCS falla.
            Dim incident As New UnregisteredScanRejection With {
                .ContainerId = activeContainer.Id,
                .ActorUserId = SessionContext.UserId,
                .RejectionType = kind,
                .SsiCode = If(resolvedSsi, If(IsJohnDeereClientScan(), "", firstQr.Text.Trim())),
                .ClientCode = If(resolvedClient, If(IsJohnDeereClientScan(),
                    firstQr.Text.Trim(), secondQr.Text.Trim())),
                .Reason = detail
            }
            ScanRejectionHold.Save(incident)
            Dim info = RejectionAuthorizationData.Register(
                incident.ContainerId, incident.RejectionType, incident.SsiCode,
                incident.ClientCode, incident.Reason, incident.EventToken)
            If info Is Nothing Then Throw New InvalidOperationException("No se confirmó el bloqueo del pallet.")
            ScanRejectionHold.ClearIfRegistered(activeContainer.Id)
            Using dialog As New ScanRejectionForm(info, activeContainer.Code)
                dialog.ShowDialog(FindForm())
            End Using
            firstQr.Clear()
            secondQr.Clear()
        Catch ex As Exception
            ' Si falla el almacenamiento local, el proceso en memoria se detiene.
            Try
                If ScanRejectionHold.Pending() Is Nothing Then rejectionStorageFailed = True
            Catch
                rejectionStorageFailed = True
            End Try
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "RECHAZO — intervención de TI requerida: " & ex.Message
            MessageBox.Show(detail & Environment.NewLine & Environment.NewLine &
                            "No se pudo confirmar el bloqueo en CCS: " & ex.Message &
                            Environment.NewLine & "Detén el escaneo y notifica a TI.",
                            "PIEZA RECHAZADA — DETENER ESTACIÓN",
                            MessageBoxButtons.OK, MessageBoxIcon.Stop)
            ' No continuar mientras falle la comprobacion del bloqueo en CCS.
        End Try
    End Sub

    Private Sub VerifyAndRecord()
        If Not ccsAvailable Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "CCS no está confirmado. Escaneo detenido."
            Return
        End If
        If autoScanBusy Then Return
        autoScanBusy = True
        Try
            If activeContainer Is Nothing OrElse activeContainer.Status <> "OPEN" Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "Abre un pallet antes de escanear piezas."
                Return
            End If
            If activeContainer.CurrentLevel Is Nothing OrElse
               activeContainer.CurrentLevel.ScannedPieces >= activeContainer.CurrentLevel.RequiredPieces Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "Confirma el nivel completo antes de escanear más piezas."
                Return
            End If
            If Not RejectionAllowsScan() Then Return
            VerifyQrFormat()
            If recordButton.Enabled Then
                RecordPiece(Me, EventArgs.Empty)
            Else
                firstQr.Focus()
            End If
        Finally
            autoScanBusy = False
        End Try
    End Sub

    Public Sub LoadStation()
        operatorValue.Text = If(SessionContext.FullName, "")
        customerValue.Text = If(SessionContext.BusinessUnitName, "")
        clockValue.Text = DateTime.Now.ToString("dd/MM/yyyy  HH:mm:ss")
        Try
            palletFormat = PalletIdSettings.Load()
            parts = PalletConfigurationData.GetParts().
                Where(Function(p) p.BusinessUnitId.HasValue AndAlso
                       p.BusinessUnitId.Value = SessionContext.BusinessUnitId).
                OrderBy(Function(p) p.Number).ToList()
            partPicker.DataSource = Nothing
            partPicker.DataSource = parts
            partPicker.SelectedIndex = -1
            selectedConfiguration = Nothing
            selectedRule = Nothing
            selectedFields.Clear()
            modelReadinessProblem = "Selecciona un modelo."
            activePartTitle.Text = "Selecciona un número de parte"
            buildState.Text = "Esperando contenedor y modelo"
            ShowConfiguredPalletMetrics()
            activeContainer = Nothing
            UpdatePackageLabels()
            lbl_lot.Text = "P######"
            scanTable = New System.Data.DataTable()
            displayedContainerId = 0
            serialSearch.Clear()
            serialResultCount.Text = "0 / 0 piezas"
            DataGridView1.DataSource = Nothing
            ResetVerification()
            scannedList.Items.Clear()
            scannedList.Items.Add("Abre o recupera un contenedor para ver sus piezas.")
            ruleSummary.Text = "Ejemplo de contenedor: " & palletFormat.Example() &
                               Environment.NewLine & "Q-Wall PASS: Verificar al escanear" &
                               Environment.NewLine & "Prevención de duplicados: SQL UNIQUE(product_id)"
            containerInput.Clear()
            firstQr.Clear()
            secondQr.Clear()
            ConfigureScanMode()
            UpdateScannerAvailability()

            ' Restore the workstation's active pallet after logout/restart.
            Dim lockedCode = StationSettings.ReadLockedPallet()
            If lockedCode <> "" Then
                Dim saved = PaSPackingData.FindContainer(lockedCode)
                If saved Is Nothing Then
                    ' CCS respondió correctamente: este código ya no existe.
                    ' Es seguro quitar el bloqueo LOCAL solo si no queda ninguna
                    ' operación durable o rechazo sin registrar por conciliar.
                    ' Si CCS falla por red/SQL, FindContainer lanza excepción y
                    ' NO entra a este bloque; la estación permanece bloqueada.
                    Dim pendingSql = ConnectionRecovery.Pending()
                    Dim pendingRejection = ScanRejectionHold.Pending()
                    If pendingSql IsNot Nothing OrElse pendingRejection IsNot Nothing Then
                        Throw New InvalidOperationException(
                            "CCS ya no encuentra el pallet " & lockedCode &
                            ", pero existen operaciones o rechazos locales pendientes de revisión. " &
                            "No se liberó el bloqueo para evitar perder una operación. Solicita revisión de TI.")
                    End If
                    StationSettings.UnlockPallet(lockedCode)
                    containerInput.Clear()
                    UpdateScannerAvailability()
                    scanStatus.ForeColor = Color.DarkOrange
                    scanStatus.Text = "El pallet " & lockedCode &
                                      " ya no existe en CCS. Se liberó el bloqueo local " &
                                      "y puedes escanear un nuevo contenedor."
                ElseIf saved.Status = "OPEN" Then
                    Dim model = parts.FirstOrDefault(Function(x) x.Id = saved.PartId)
                    If model Is Nothing Then
                        Throw New InvalidOperationException(
                            "El pallet abierto " & lockedCode &
                            " pertenece a otro cliente/modelo. Termínalo antes de cambiar la configuración.")
                    End If
                    partPicker.SelectedItem = model
                    containerInput.Text = lockedCode
                    activeContainer = saved
                    RefreshContainer()
                    scanStatus.Text = "Se recuperó el pallet bloqueado " & lockedCode &
                                      ". Termina o autoriza el cierre parcial antes de cambiar."
                Else
                    If ConnectionRecovery.Pending() Is Nothing AndAlso
                       ScanRejectionHold.Pending() Is Nothing Then
                        StationSettings.UnlockPallet(lockedCode)
                    Else
                        Throw New InvalidOperationException(
                            "El pallet terminó, pero hay operaciones locales sin conciliar. " &
                            "Se conserva el bloqueo de estación.")
                    End If
                End If
            End If
            containerInput.Focus()
        Catch ex As Exception
            verifyButton.Enabled = False
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "No se pudo cargar la configuración del escáner: " & ex.Message
        End Try
    End Sub

    ' A model is eligible only when its current CCS configuration and exact
    ' supported scan-field layout are valid. Always reload before NEW open.
    Private Function RefreshSelectedModelReadiness(part As PaSPart) As String
        selectedConfiguration = Nothing
        selectedRule = Nothing
        selectedFields.Clear()
        If part Is Nothing Then
            modelReadinessProblem = "Selecciona un modelo."
            Return modelReadinessProblem
        End If
        selectedConfiguration = PalletConfigurationData.GetConfiguration(part.Id)
        Dim matching = ScanRulesData.ReadRules().Where(
            Function(r) r.PartId = part.Id AndAlso
                        r.CustomerId = SessionContext.BusinessUnitId AndAlso
                        r.IsActive).ToList()
        If matching.Count > 1 Then
            modelReadinessProblem = "Hay varias reglas activas para este modelo. Configura solo una."
            Return modelReadinessProblem
        End If
        selectedRule = matching.FirstOrDefault()
        If selectedRule IsNot Nothing Then
            selectedFields = ScanRulesData.ReadFields(selectedRule.Id)
        End If
        modelReadinessProblem = PalletReadinessValidator.GetProblem(
            part, selectedConfiguration, selectedRule, selectedFields,
            SessionContext.BusinessUnitId)
        Return modelReadinessProblem
    End Function

    Private Sub PartChanged(sender As Object, e As EventArgs)
        activeContainer = Nothing
        ResetVerification()
        selectedConfiguration = Nothing
        selectedRule = Nothing
        selectedFields.Clear()
        modelReadinessProblem = "Selecciona un modelo."
        ShowConfiguredPalletMetrics()
        Dim part = TryCast(partPicker.SelectedItem, PaSPart)
        UpdatePackageLabels()
        If part Is Nothing Then
            ConfigureScanMode()
            UpdateScannerAvailability()
            Return
        End If
        activePartTitle.Text = part.DisplayName
        Try
            Dim problem = RefreshSelectedModelReadiness(part)
            buildState.Text = If(problem <> "", "Modelo no listo: " & problem,
                "Contenedor: " & containerInput.Text.Trim().ToUpperInvariant() &
                " | " & selectedConfiguration.Levels.Count & " niveles configurados")
            ShowConfiguredPalletMetrics()
            ruleSummary.Text = If(selectedRule Is Nothing,
                "Regla de escaneo: Inactiva / no disponible",
                "Escaneos configurados: " & selectedRule.ScanCount &
                Environment.NewLine & "Requiere coincidencia: " &
                If(selectedRule.RequiresMatch, "Yes", "No")) &
                Environment.NewLine & "Q-Wall PASS: Verificar al escanear" &
                Environment.NewLine & "Prevención de duplicados: SQL UNIQUE(product_id)" &
                Environment.NewLine & "Formato de contenedor: Configuración general"
        Catch ex As Exception
            modelReadinessProblem = "No se pudo validar el modelo en CCS: " & ex.Message
            buildState.Text = "No se pudo leer la configuración."
            ruleSummary.Text = modelReadinessProblem
        End Try
        firstQr.Clear()
        secondQr.Clear()
        ConfigureScanMode()
        UpdateScannerAvailability()
    End Sub

    Private Function IsJohnDeereClientScan() As Boolean
        Dim part = TryCast(partPicker.SelectedItem, PaSPart)
        Return part IsNot Nothing AndAlso
            String.Equals(part.BusinessUnit.Trim(), "JOHN DEERE",
                          StringComparison.OrdinalIgnoreCase) AndAlso
            selectedRule IsNot Nothing AndAlso selectedRule.ScanCount = 1 AndAlso
            selectedFields.Count = 1 AndAlso selectedFields(0).ScanIndex = 0 AndAlso
            selectedFields(0).FieldTarget = "volvoSerialNumber"
    End Function

    Private Sub ConfigureScanMode()
        Dim singleScan = selectedRule IsNot Nothing AndAlso selectedRule.ScanCount = 1
        Dim clientOnly = IsJohnDeereClientScan()
        ssiCaption.Text = If(clientOnly, "01  QR DEL CLIENTE", "01  SERIE SSI")
        scanHelp.Text = If(clientOnly, "Escanea el QR del cliente John Deere una vez.",
            If(singleScan, "Escanea SSI una vez. La serie del cliente se genera según el modelo.",
                "Escanea primero SSI y luego cliente. Presiona Enter después de cada código."))
        clientScanLabel.Text = If(clientOnly, "SERIE DEL CLIENTE — CONFIRMADA EN Q-WALL",
            If(singleScan, "SERIE DEL CLIENTE — VISTA AUTOMÁTICA",
                "ESCANEO 2 — SERIE DEL CLIENTE"))
        secondQr.ReadOnly = singleScan
        secondQr.TabStop = Not singleScan
        secondQr.BackColor = If(singleScan, Color.FromArgb(242, 247, 252), Color.White)
        secondQr.Clear()
    End Sub

    Private Sub UpdateScannerAvailability()
        Dim part = TryCast(partPicker.SelectedItem, PaSPart)
        Dim validContainer = palletFormat IsNot Nothing AndAlso palletFormat.IsValid(containerInput.Text)
        verifyButton.Enabled = ccsAvailable AndAlso validContainer AndAlso part IsNot Nothing AndAlso
                               String.IsNullOrEmpty(modelReadinessProblem) AndAlso
                               selectedConfiguration IsNot Nothing AndAlso selectedConfiguration.IsActive AndAlso
                               selectedRule IsNot Nothing AndAlso
                               (selectedRule.ScanCount = 1 OrElse selectedRule.ScanCount = 2)
        If Not ccsAvailable Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "Sin confirmación de CCS: escaneo bloqueado."
        ElseIf Not validContainer Then
            scanStatus.Text = "Ingresa un ID de contenedor conforme a Configuración general."
        ElseIf Not String.IsNullOrEmpty(modelReadinessProblem) Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = modelReadinessProblem
        Else
            scanStatus.Text = If(selectedRule.ScanCount = 1,
                "Listo para escanear SSI; la serie del cliente se generará tras validar el formato.",
                "Listo para escanear ambas etiquetas.")
            scanStatus.ForeColor = navy
        End If
        UpdatePackingButtons()
    End Sub

    Private Sub SetQWallStatus(value As String)
        Dim lines = ruleSummary.Text.Split(New String() {Environment.NewLine},
                                          StringSplitOptions.None)
        For index As Integer = 0 To lines.Length - 1
            If lines(index).StartsWith("Q-Wall PASS:", StringComparison.Ordinal) Then
                lines(index) = "Q-Wall PASS: " & value
            End If
        Next
        ruleSummary.Text = String.Join(Environment.NewLine, lines)
    End Sub

    Private Sub ResetVerification()
        verifiedSsi = ""
        verifiedClient = ""
        verifiedScanInput = ""
        recordButton.Enabled = False
    End Sub

    Private Sub UpdatePackingButtons()
        Dim openNow = activeContainer IsNot Nothing AndAlso activeContainer.Status = "OPEN"
        Dim current As PaSPackedLevel = Nothing
        If openNow Then current = activeContainer.CurrentLevel
        Dim pendingOp = ConnectionRecovery.Pending()
        Dim pendingRejection = ScanRejectionHold.Pending() IsNot Nothing
        Dim pending = pendingOp IsNot Nothing OrElse pendingRejection OrElse rejectionStorageFailed
        Dim canWrite = ccsAvailable AndAlso Not pending
        pendingButton.Enabled = pending
        If pending Then
            scanStatus.ForeColor = Color.DarkRed
            If pendingOp IsNot Nothing Then
                scanStatus.Text = "Operación SQL pendiente: " & pendingOp.Kind &
                                  " (contenedor " & pendingOp.ContainerId & "). Revisa la conciliación."
            Else
                scanStatus.Text = "Rechazo local sin conciliar. No continuar el empaque."
            End If
        End If
        Dim lockedCode = StationSettings.ReadLockedPallet()
        Dim locked = openNow OrElse lockedCode <> ""
        containerInput.ReadOnly = locked
        partPicker.Enabled = Not locked
        openButton.Enabled = canWrite AndAlso Not openNow AndAlso lockedCode = ""
        Dim part = TryCast(partPicker.SelectedItem, PaSPart)
        verifyButton.Enabled = canWrite AndAlso
            palletFormat IsNot Nothing AndAlso palletFormat.IsValid(containerInput.Text) AndAlso
            part IsNot Nothing AndAlso String.IsNullOrEmpty(modelReadinessProblem) AndAlso
            selectedConfiguration IsNot Nothing AndAlso
            selectedConfiguration.IsActive AndAlso selectedRule IsNot Nothing AndAlso
            (selectedRule.ScanCount = 1 OrElse selectedRule.ScanCount = 2)
        recordButton.Enabled = canWrite AndAlso openNow AndAlso current IsNot Nothing AndAlso
            String.IsNullOrEmpty(modelReadinessProblem) AndAlso
            verifiedSsi <> "" AndAlso verifiedClient <> "" AndAlso
            firstQr.Text.Trim() = verifiedScanInput AndAlso
            selectedRule IsNot Nothing AndAlso
            (selectedRule.ScanCount = 1 OrElse secondQr.Text.Trim() = verifiedClient)
        levelButton.Enabled = canWrite AndAlso openNow AndAlso current IsNot Nothing AndAlso
            current.ScannedPieces = current.RequiredPieces
        closePallet.Enabled = canWrite AndAlso openNow AndAlso current Is Nothing AndAlso
            activeContainer.Levels.Count > 0 AndAlso
            activeContainer.Levels.All(Function(l) l.Status = "CLOSED" AndAlso
                                      l.ScannedPieces = l.RequiredPieces)
        partialButton.Enabled = canWrite AndAlso openNow AndAlso
            activeContainer.PieceTotal > 0 AndAlso
            activeContainer.PieceTotal < activeContainer.RequiredTotal
        cancelEmptyButton.Enabled = canWrite AndAlso openNow AndAlso
            activeContainer.PieceTotal = 0 AndAlso
            activeContainer.ClosedLevels = 0
        confirmAgain.Enabled = levelButton.Enabled
        confirmAgain.Visible = levelButton.Enabled
        confirmAgain.Text = If(current IsNot Nothing AndAlso
                               current.LevelNumber = activeContainer.Levels.Count,
                               If(PackageNoun() = "caja", "Confirmar cierre final de la caja",
                                  "Confirmar cierre final del pallet"),
                               "Confirmar nivel empacado")
    End Sub

    Private Sub ReviewPendingSql(sender As Object, e As EventArgs)
        Try
            Dim p = ConnectionRecovery.Pending()
            If p Is Nothing Then
                AfterRecovery()
                Return
            End If
            Dim description = ConnectionRecovery.DescribePending()
            Dim result = ConnectionRecovery.CheckAndRecover()
            If ConnectionRecovery.Pending() Is Nothing Then
                AfterRecovery(result)
                MessageBox.Show(
                    description & Environment.NewLine & Environment.NewLine &
                    "CCS result: " & result & Environment.NewLine &
                    "No quedan operaciones pendientes. Los controles están disponibles.",
                    "Operación SQL conciliada", MessageBoxButtons.OK,
                    MessageBoxIcon.Information)
                Return
            End If
            Dim current = ConnectionRecovery.Pending()
            If current IsNot Nothing AndAlso current.ReviewRequired AndAlso current.RejectedBySql Then
                If MessageBox.Show(
                    description & Environment.NewLine & Environment.NewLine &
                    "CCS no contiene la operación rechazada. " &
                    "¿Descartar SOLO este intento rechazado? No se eliminarán piezas de CCS." &
                    Environment.NewLine &
                    "Si aún falta empacar la pieza, vuelve a escanearla y verificarla.",
                    "El rechazo de SQL requiere confirmación",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) = DialogResult.Yes Then
                    ConnectionRecovery.DismissRejectedAfterCheck()
                    AfterRecovery()
                    MessageBox.Show(
                        "Intento rechazado descartado después de verificar CCS. " &
                        "No se modificaron registros de empaque en SQL.",
                        "Escáner desbloqueado", MessageBoxButtons.OK,
                        MessageBoxIcon.Information)
                End If
            Else
                MessageBox.Show(
                    description & Environment.NewLine &
                    "La operación sigue sin resolverse. El escáner permanece bloqueado.",
                    "Esperando SQL", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            End If
        Catch ex As Exception
            MessageBox.Show(
                "No se pudo conciliar la operación SQL. El escáner permanece bloqueado." &
                Environment.NewLine & ex.Message,
                "Error al conciliar SQL", MessageBoxButtons.OK,
                MessageBoxIcon.Error)
        End Try
    End Sub

    Private Sub OpenOrLoadContainer(sender As Object, e As EventArgs)
        Try
            Dim part = TryCast(partPicker.SelectedItem, PaSPart)
            If part Is Nothing Then Throw New InvalidOperationException("Selecciona un modelo.")
            Dim code = containerInput.Text.Trim().ToUpperInvariant()
            Dim lockedCode = StationSettings.ReadLockedPallet()
            If lockedCode <> "" AndAlso Not String.Equals(code, lockedCode,
                                                          StringComparison.OrdinalIgnoreCase) Then
                Throw New InvalidOperationException(
                    "Termina el pallet " & lockedCode & " antes de abrir otro pallet.")
            End If
            If activeContainer IsNot Nothing AndAlso activeContainer.Status = "OPEN" AndAlso
               Not String.Equals(activeContainer.Code, code, StringComparison.OrdinalIgnoreCase) Then
                Throw New InvalidOperationException(
                    "Completa o cierra parcialmente el pallet actual antes de cambiar.")
            End If
            If Not PalletIdSettings.Load().IsValid(code) Then
                Throw New InvalidOperationException("El formato del contenedor no coincide con Configuración general.")
            End If

            Dim existing = PaSPackingData.FindContainer(code)
            If existing Is Nothing Then
                ' UI selection may have been loaded minutes before the operator
                ' scanned the pallet. Validate current CCS values immediately.
                Dim problem = RefreshSelectedModelReadiness(part)
                If problem <> "" Then
                    UpdateScannerAvailability()
                    Throw New InvalidOperationException(
                        "No se puede abrir " & code & " para " & part.Number & ": " & problem)
                End If
                Dim createdId = PaSPackingData.OpenContainer(code, part.Id)
                activeContainer = PaSPackingData.ReadContainer(createdId)
            Else
                If existing.PartId <> part.Id Then
                    Dim actual = parts.FirstOrDefault(Function(p) p.Id = existing.PartId)
                    Dim actualNumber = If(actual Is Nothing,
                        "ID " & existing.PartId, actual.Number)
                    Throw New InvalidOperationException(
                        "El pallet " & code & " está asociado al modelo " & actualNumber &
                        ", no a " & part.Number & ". No se cambiará su modelo al escanearlo. " &
                        "Si está cancelado y vacío, usa Historial > Corregir modelo vacío.")
                End If
                If existing.Status <> "OPEN" Then
                    Throw New InvalidOperationException(PalletStatusMessages.ForExisting(
                        code, existing.Status))
                End If
                Dim problem = RefreshSelectedModelReadiness(part)
                If problem <> "" Then
                    UpdateScannerAvailability()
                    Throw New InvalidOperationException(
                        "El pallet " & code & " está abierto, pero el modelo no está listo para escanear: " & problem)
                End If
                activeContainer = existing
            End If
            If activeContainer.Status = "OPEN" Then
                StationSettings.LockPallet(code)
            End If
            ResetVerification()
            RefreshContainer()
            scanStatus.ForeColor = Color.DarkGreen
            scanStatus.Text = "Listo para escanear la serie SSI."
            firstQr.Focus()
        Catch ex As Exception
            ShowPackingError(ex)
        End Try
    End Sub

    Public Sub RefreshAfterHistory()
        ' A correction may have changed the active pallet. Preserve selection,
        ' reload authoritative SQL state, and invalidate any pre-verified QR.
        ResetVerification()
        If activeContainer IsNot Nothing Then
            RefreshContainer()
            If activeContainer.Status <> "OPEN" AndAlso
               ConnectionRecovery.Pending() Is Nothing AndAlso
               ScanRejectionHold.Pending() Is Nothing Then
                ResetAfterPalletClosed(activeContainer.Code)
            End If
        End If
    End Sub

    ' Indicadores sin pallet abierto: muestran la configuración del modelo seleccionado.
    Private Function PackageNoun() As String
        Dim part = TryCast(partPicker.SelectedItem, PaSPart)
        Dim kind = If(activeContainer Is Nothing,
                      If(part Is Nothing, "PALLET", part.PackagingType),
                      activeContainer.PackagingType)
        Return If(String.Equals(kind, "BOX", StringComparison.OrdinalIgnoreCase),
                  "caja", "pallet")
    End Function

    Private Sub UpdatePackageLabels()
        Dim unit = PackageNoun()
        captionContainer.Text = If(unit = "caja", "N.º DE CAJA:", "N.º DE PALLET:")
        Label1.Text = captionContainer.Text
        progressTitle.Text = If(unit = "caja", "AVANCE DE CAJA", "AVANCE DEL PALLET")
        lblPalletPiecesCaption.Text = If(unit = "caja", "PIEZAS POR CAJA", "PIEZAS POR PALLET")
    End Sub

    Private Sub ShowConfiguredPalletMetrics()
        Dim configuration = selectedConfiguration
        If configuration Is Nothing OrElse Not configuration.IsActive Then
            lblLevelsCount.Text = "0 / 0"
            lblLevelPiecesCount.Text = "0 / 0"
            lblPalletPiecesCount.Text = "0 / 0"
        Else
            lblLevelsCount.Text = "0 / " & configuration.Levels.Count
            lblLevelPiecesCount.Text = If(configuration.Levels.Count > 0,
                "0 / " & configuration.Levels(0), "0 / 0")
            lblPalletPiecesCount.Text = "0 / " & configuration.TotalPieces
        End If
    End Sub

    Private Shared Function EstadoPalletVisible(status As String) As String
        Select Case If(status, "").ToUpperInvariant()
            Case "OPEN"
                Return "ABIERTO"
            Case "CLOSED"
                Return "CERRADO"
            Case "PARTIAL"
                Return "PARCIAL"
            Case "TRANSFERRED"
                Return "TRANSFERIDO"
            Case "CANCELLED"
                Return "CANCELADO"
            Case Else
                Return status
        End Select
    End Function

    Private Sub RefreshContainer()
        If activeContainer Is Nothing Then Return
        activeContainer = PaSPackingData.ReadContainer(activeContainer.Id)
        If activeContainer Is Nothing Then
            Throw New InvalidOperationException("No se encontró el contenedor.")
        End If
        UpdatePackageLabels()
        lbl_lot.Text = activeContainer.Code
        RefreshLevelScanGrid()
        Dim current = activeContainer.CurrentLevel
        Dim actual = activeContainer.PieceTotal
        Dim required = activeContainer.RequiredTotal
        lblLevelsCount.Text = activeContainer.ClosedLevels & " / " & activeContainer.Levels.Count
        Dim visibleLevel = If(current, activeContainer.Levels.
            OrderByDescending(Function(level) level.LevelNumber).FirstOrDefault())
        lblLevelPiecesCount.Text = If(visibleLevel Is Nothing, "0 / 0",
            visibleLevel.ScannedPieces & " / " & visibleLevel.RequiredPieces)
        lblPalletPiecesCount.Text = actual & " / " & required
        Dim percentage = If(required > 0,
            Math.Min(100, CInt(Math.Truncate(CDbl(actual) * 100.0 / required))), 0)

        levelTiles.SuspendLayout()
        Try
            levelTiles.Controls.Clear()
            For Each level In activeContainer.Levels.OrderBy(Function(x) x.LevelNumber)
                Dim isClosed = level.Status = "CLOSED"
                Dim isFull = level.ScannedPieces = level.RequiredPieces
                Dim tileColor As System.Drawing.Color = If(isClosed, System.Drawing.Color.FromArgb(28, 113, 83),
                               If(isFull, System.Drawing.Color.FromArgb(196, 128, 40), PaSTheme.Navy))
                Dim tile As New Label With {
                    .Text = "L" & level.LevelNumber & "  " &
                            level.ScannedPieces & "/" & level.RequiredPieces &
                            If(isClosed, "  ✓", ""),
                    .TextAlign = ContentAlignment.MiddleCenter,
                    .Size = New Size(118, 38),
                    .Margin = New Padding(0, 0, 9, 4),
                    .BackColor = tileColor,
                    .ForeColor = Color.White,
                    .Font = New Font("Segoe UI", 10, FontStyle.Bold)
                }
                levelTiles.Controls.Add(tile)
            Next
        Finally
            levelTiles.ResumeLayout()
        End Try

        buildState.Text = If(PackageNoun() = "caja", "Caja: ", "Pallet: ") &
                          activeContainer.Code & "  |  " & EstadoPalletVisible(activeContainer.Status)
        If activeContainer.Status <> "OPEN" AndAlso
           ConnectionRecovery.Pending() Is Nothing AndAlso
           ScanRejectionHold.Pending() Is Nothing Then
            StationSettings.UnlockPallet(activeContainer.Code)
        End If
        scannedList.Items.Clear()
        If activeContainer.Pieces.Count = 0 Then
            scannedList.Items.Add("No hay piezas registradas.")
        Else
            For Each piece In activeContainer.Pieces
                scannedList.Items.Add("Nivel " & piece.LevelNumber & " | " &
                    piece.SsiCode & " | " & piece.ClientCode)
            Next
        End If
        UpdatePackingButtons()
    End Sub

    ' Lista todas las piezas confirmadas del pallet, sin reiniciarse entre niveles.
    ' La información proviene del estado real actualizado de SQL Server CCS.
    Private Sub RefreshLevelScanGrid()
        Dim rows As New System.Data.DataTable()
        rows.Columns.Add("ContainerCode", GetType(String))
        rows.Columns.Add("SsiModel", GetType(String))
        rows.Columns.Add("LevelNumber", GetType(Integer))
        rows.Columns.Add("PieceNumber", GetType(Integer))
        rows.Columns.Add("SsiSerial", GetType(String))
        rows.Columns.Add("ClientSerial", GetType(String))
        rows.Columns.Add("ScanTime", GetType(String))

        If activeContainer IsNot Nothing Then
            Dim selectedPart = parts.FirstOrDefault(Function(p) p.Id = activeContainer.PartId)
            Dim modelNumber = If(selectedPart Is Nothing, "", selectedPart.Number)
            Dim pieceNumber As Integer = 0
            For Each piece In activeContainer.Pieces.
                OrderBy(Function(p) p.ScannedAt).ThenBy(Function(p) p.ProductId)
                pieceNumber += 1
                rows.Rows.Add(activeContainer.Code, modelNumber, piece.LevelNumber,
                              pieceNumber, piece.SsiCode, piece.ClientCode,
                              piece.ScannedAt.ToString("dd/MM/yyyy HH:mm:ss"))
            Next
        End If

        If activeContainer IsNot Nothing AndAlso
           displayedContainerId <> activeContainer.Id Then
            displayedContainerId = activeContainer.Id
            serialSearch.Clear()
        End If
        scanTable = rows
        ApplySerialFilter()
    End Sub

    ' Filtra ambas columnas de SN por coincidencia parcial, sin consultar ni
    ' editar SQL. ImportRow conserva numero de pieza/nivel, aun al filtrar.
    Private Sub ApplySerialFilter()
        If IsDisposed OrElse serialSearch Is Nothing Then Return
        Dim textToFind = serialSearch.Text.Trim()
        If scanTable.Columns.Count = 0 Then
            DataGridView1.DataSource = Nothing
            serialResultCount.Text = "0 / 0 piezas"
            Return
        End If
        Dim filtered = scanTable.Clone()
        For Each row As System.Data.DataRow In scanTable.Rows
            Dim matches = textToFind.Length = 0 OrElse
                Convert.ToString(row("SsiSerial")).IndexOf(
                    textToFind, StringComparison.OrdinalIgnoreCase) >= 0 OrElse
                Convert.ToString(row("ClientSerial")).IndexOf(
                    textToFind, StringComparison.OrdinalIgnoreCase) >= 0
            If matches Then filtered.ImportRow(row)
        Next
        DataGridView1.DataSource = filtered
        DataGridView1.ClearSelection()
        serialResultCount.Text = filtered.Rows.Count & " / " &
                                 scanTable.Rows.Count & " piezas"
    End Sub

    Private Sub FocusScannerInput()
        If activeContainer IsNot Nothing AndAlso activeContainer.Status = "OPEN" Then
            firstQr.Focus()
        Else
            containerInput.Focus()
        End If
    End Sub

    ' Designer mantiene las posiciones base. Al maximizar, las regiones crecen
    ' con la ventana; en una pantalla demasiado pequena aparece scroll.
    Private Sub LayoutScannerSurface()
        If scannerLayoutBusy OrElse IsDisposed OrElse
           mainLayout Is Nothing OrElse mainLayout.ClientSize.Width <= 0 Then Return
        scannerLayoutBusy = True
        Try
            Const horizontalPadding As Integer = 12
            Const topPanels As Integer = 97
            Const topPanelsHeight As Integer = 310
            Const panelGap As Integer = 8
            Const filterTop As Integer = 414
            Const gridTop As Integer = 456

            mainLayout.AutoScrollMinSize = New Size(1150, 660)
            Dim contentWidth = Math.Max(1150, mainLayout.ClientSize.Width) -
                               horizontalPadding * 2
            Dim contentHeight = Math.Max(660, mainLayout.ClientSize.Height)

            mainLayout.SuspendLayout()
            headerPage.SetBounds(horizontalPadding, 10, contentWidth, 82)
            headerLayout.SetBounds(0, 0, contentWidth, 82)
            LayoutScannerHeader(contentWidth)

            Dim scanWidth = Math.Max(442, CInt(Math.Floor(contentWidth * 0.38R)))
            Dim progressWidth = contentWidth - scanWidth - panelGap
            scanArea.SetBounds(horizontalPadding, topPanels, scanWidth, topPanelsHeight)
            progressArea.SetBounds(horizontalPadding + scanWidth + panelGap,
                                   topPanels, progressWidth, topPanelsHeight)
            firstQr.Width = scanWidth - 38
            secondQr.Width = scanWidth - 38
            scanHelp.Width = scanWidth - 36
            scanStatus.Width = scanWidth - 36
            LayoutProgressIndicators(progressWidth)

            serialFilterBar.SetBounds(horizontalPadding, filterTop, contentWidth, 36)
            Dim searchWidth = Math.Min(440, Math.Max(220, contentWidth - 450))
            serialSearch.SetBounds(148, 3, searchWidth, 28)
            clearSerialSearch.SetBounds(155 + searchWidth, 3, 96, 28)
            serialResultCount.SetBounds(contentWidth - 172, 8, 165, 22)
            DataGridView1.SetBounds(horizontalPadding, gridTop, contentWidth,
                                    Math.Max(180, contentHeight - gridTop - 12))
        Finally
            mainLayout.ResumeLayout(True)
            scannerLayoutBusy = False
        End Try
    End Sub

    Private Sub LayoutScannerHeader(width As Integer)
        Dim modelWidth = CInt(Math.Floor(width * 0.22R))
        Dim containerWidth = CInt(Math.Floor(width * 0.17R))
        Dim operatorWidth = CInt(Math.Floor(width * 0.16R))
        Dim customerWidth = CInt(Math.Floor(width * 0.1R))
        Dim timeWidth = CInt(Math.Floor(width * 0.16R))
        Dim x As Integer = 0
        headerModelCell.SetBounds(x, 0, modelWidth, 82)
        partPicker.Width = modelWidth - 18
        x += modelWidth
        headerContainerCell.SetBounds(x, 0, containerWidth, 82)
        containerInput.Width = containerWidth - 18
        x += containerWidth
        headerOperatorCell.SetBounds(x, 0, operatorWidth, 82)
        operatorValue.Width = operatorWidth - 20
        x += operatorWidth
        headerCustomerCell.SetBounds(x, 0, customerWidth, 82)
        customerValue.Width = customerWidth - 18
        x += customerWidth
        headerTimeCell.SetBounds(x, 0, timeWidth, 82)
        clockValue.Width = timeWidth - 18
        x += timeWidth
        activeStrip.SetBounds(x, 0, width - x, 82)
        activePartTitle.Width = Math.Max(60, activeStrip.Width - 12)
        buildState.Width = Math.Max(60, activeStrip.Width - 12)
    End Sub

    Private Sub LayoutProgressIndicators(width As Integer)
        ' Distribucion en tres columnas sin que las cifras se superpongan.
        Dim countWidth = (width - 32) \ 3
        Dim startX As Integer = 16
        Dim counterFont As Font = If(width < 740, compactCounterFont,
                                     If(width < 900, mediumCounterFont, largeCounterFont))
        Dim captions As Label() = {lblLevelPiecesCaption, lblLevelsCaption,
                                   lblPalletPiecesCaption}
        Dim counts As Label() = {lblLevelPiecesCount, lblLevelsCount,
                                 lblPalletPiecesCount}
        For index = 0 To 2
            Dim columnX = startX + countWidth * index
            captions(index).SetBounds(columnX, 60, countWidth - 6, 26)
            counts(index).SetBounds(columnX, 90, countWidth - 6, 98)
            counts(index).Font = counterFont
        Next
        Label1.AutoSize = False
        lbl_lot.AutoSize = False
        Label1.SetBounds(Math.Max(215, width - 312), 8, 155, 38)
        lbl_lot.SetBounds(Math.Max(372, width - 156), 6, 151, 39)
        confirmAgain.SetBounds(width - 112, 208, 97, 97)
        levelTiles.SetBounds(18, 208, Math.Max(180, width - 142), 97)
    End Sub

    Private Sub ResetAfterPalletClosed(closedCode As String)
        ' The source has already reached a terminal SQL status; unlock the
        ' station and clear the visible Container field for the next pallet.
        StationSettings.UnlockPallet(closedCode)
        activeContainer = Nothing
        ResetVerification()
        firstQr.Clear()
        secondQr.Clear()
        containerInput.Clear()
        scannedList.Items.Clear()
        scannedList.Items.Add("No hay " & PackageNoun() & " activo. Ingresa o escanea el siguiente código.")
        lbl_lot.Text = "P######"
        scanTable = New System.Data.DataTable()
        displayedContainerId = 0
        serialSearch.Clear()
        DataGridView1.DataSource = Nothing
        serialResultCount.Text = "0 / 0 piezas"
        levelTiles.Controls.Clear()
        ' Un pallet terminado no debe mostrar los totales de la configuración
        ' del modelo anterior. Los tres contadores quedan realmente en cero.
        lblLevelsCount.Text = "0 / 0"
        lblLevelPiecesCount.Text = "0 / 0"
        lblPalletPiecesCount.Text = "0 / 0"
        buildState.Text = If(PackageNoun() = "caja",
                             "Listo para la siguiente caja", "Listo para el siguiente pallet")
        UpdatePackageLabels()
        SetQWallStatus("Verificar al escanear")
        UpdateScannerAvailability()
        containerInput.Focus()
    End Sub

    Public Sub LoadTransferredPallet(destinationCode As String)
        If ConnectionRecovery.Pending() IsNot Nothing Then
            Throw New InvalidOperationException("Resuelve la operación SQL pendiente antes de cargar una transferencia.")
        End If
        Dim locked = StationSettings.ReadLockedPallet()
        If locked <> "" AndAlso Not String.Equals(locked, destinationCode,
                                                   StringComparison.OrdinalIgnoreCase) Then
            Throw New InvalidOperationException(
                "Termina el pallet " & locked & " antes de cargar el pallet transferido.")
        End If
        Dim pallet = PaSPackingData.FindContainer(destinationCode)
        If pallet Is Nothing OrElse pallet.Status <> "OPEN" Then
            Throw New InvalidOperationException("El pallet de destino transferido no está ABIERTO.")
        End If
        Dim part = parts.FirstOrDefault(Function(x) x.Id = pallet.PartId)
        If part Is Nothing Then
            Throw New InvalidOperationException(
                "El modelo del pallet de destino no está disponible para el cliente de esta estación.")
        End If
        partPicker.SelectedItem = part
        containerInput.Text = pallet.Code
        activeContainer = pallet
        StationSettings.LockPallet(pallet.Code)
        ResetVerification()
        RefreshContainer()
        scanStatus.ForeColor = Color.DarkGreen
        scanStatus.Text = "Transferencia cargada. Continúa escaneando las piezas restantes."
    End Sub

    Public Sub AfterRecovery(Optional recoveryResult As String = "")
        ResetVerification()
        Try
            If activeContainer IsNot Nothing Then
                RefreshContainer()
                If activeContainer.Status <> "OPEN" Then
                    ResetAfterPalletClosed(activeContainer.Code)
                End If
            End If
        Catch ex As Exception
            scanStatus.Text = "Se restableció la conexión, pero falló la actualización del pallet: " & ex.Message
            Return
        End Try
        UpdateScannerAvailability()
        If recoveryResult.StartsWith("NOT CANCELLED", StringComparison.OrdinalIgnoreCase) Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "No se canceló el pallet vacío. Solicita nuevamente autorización."
        ElseIf recoveryResult.StartsWith("NOT CLOSED", StringComparison.OrdinalIgnoreCase) Then
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "No se cerró el pallet parcial. Solicita nuevamente autorización."
        Else
            scanStatus.ForeColor = Color.DarkGreen
            scanStatus.Text = "Conexión restablecida. Operación SQL pendiente conciliada."
        End If
    End Sub

    Private Sub RecordPiece(sender As Object, e As EventArgs)
        If Not recordButton.Enabled OrElse activeContainer Is Nothing Then Return
        If Not RejectionAllowsScan() Then Return
        Try
            Dim current = activeContainer.CurrentLevel
            If current Is Nothing Then Throw New InvalidOperationException("No hay nivel abierto.")
            ' Durable write-ahead intent; SQL remains the only authority for PASS.
            ConnectionRecovery.SaveBeforeSend("ADD_PIECE", activeContainer.Id,
                current.LevelNumber, verifiedSsi, verifiedClient, SessionContext.UserId)
            PaSPackingData.AddPiece(activeContainer.Id, current.LevelNumber, verifiedSsi, verifiedClient)
            ConnectionRecovery.MarkDelivered()
            ResetVerification()
            firstQr.Clear()
            secondQr.Clear()
            RefreshContainer()
            SetQWallStatus("Verificar al escanear")
            scanStatus.ForeColor = Color.DarkGreen
            scanStatus.Text = "Pieza registrada en el nivel " & current.LevelNumber & "."
            firstQr.Focus()
            If levelButton.Enabled Then PromptCompletedLevel()
        Catch ex As Exception
            ResetVerification()
            Dim sqlError = TryCast(ex, Microsoft.Data.SqlClient.SqlException)
            If sqlError IsNot Nothing AndAlso
               (sqlError.Number = 51106 OrElse sqlError.Number = 51107 OrElse
                sqlError.Number = 51108 OrElse sqlError.Number = 51109 OrElse
                sqlError.Number = 2601 OrElse sqlError.Number = 2627) Then
                ' El servidor rechazo transaccionalmente esta insercion.
                ' Verificar en CCS antes de descartar el intento durable local.
                Try
                    ConnectionRecovery.MarkBusinessRejected(ex.Message)
                    ConnectionRecovery.DismissRejectedAfterCheck()
                    If sqlError.Number = 51106 OrElse sqlError.Number = 51108 OrElse
                       sqlError.Number = 51109 Then
                        RejectPiece("QWALL_REJECT", "Q-Wall rechazó la pieza: " & ex.Message)
                    Else
                        Dim part = TryCast(partPicker.SelectedItem, PaSPart)
                        Dim location = If(part Is Nothing, "",
                            RejectionAuthorizationData.FindPackedSerial(
                                part.Id, firstQr.Text.Trim(), secondQr.Text.Trim()))
                        Dim same = activeContainer IsNot Nothing AndAlso
                            String.Equals(location, activeContainer.Code,
                                          StringComparison.OrdinalIgnoreCase)
                        RejectPiece(If(same, "DUPLICATE_SAME", "DUPLICATE_OTHER"),
                            If(location = "", "Pieza duplicada: ya se encuentra empacada.",
                               If(same, "La pieza ya esta en ESTE CONTENEDOR: ",
                                        "La pieza ya esta en OTRO CONTENEDOR: ") & location))
                    End If
                    Return
                Catch recoveryEx As Exception
                    ShowPackingError(recoveryEx)
                    Return
                End Try
            End If
            ShowPackingError(ex)
        End Try
    End Sub

    Private Sub PromptCompletedLevel()
        If autoConfirmVisible OrElse Not levelButton.Enabled OrElse
           activeContainer Is Nothing Then Return
        autoConfirmVisible = True
        Try
            ' Refresh SQL counts before showing physical packing confirmation.
            RefreshContainer()
            If Not levelButton.Enabled Then Return
            Dim current = activeContainer.CurrentLevel
            If current Is Nothing Then Return
            Dim isLast = current.LevelNumber = activeContainer.Levels.Count
            Using dialog As New PackingConfirmationForm(
                activeContainer.Code, current.LevelNumber, activeContainer.Levels.Count,
                current.RequiredPieces, isLast, activeContainer.PackagingType)
                If dialog.ShowDialog(FindForm()) <> DialogResult.OK Then
                    scanStatus.ForeColor = Color.FromArgb(149, 94, 13)
                    scanStatus.Text = "El nivel está completo. Confirma el empaque físico para continuar."
                    Return
                End If
            End Using
            CloseLevel(Me, EventArgs.Empty)
            If ConnectionRecovery.Pending() IsNot Nothing Then Return
            If isLast AndAlso closePallet.Enabled Then
                CompletePallet(Me, EventArgs.Empty)
            ElseIf activeContainer IsNot Nothing AndAlso
                   activeContainer.Status = "OPEN" Then
                scanStatus.ForeColor = Color.DarkGreen
                scanStatus.Text = "Nivel confirmado. Escanea el siguiente nivel."
                firstQr.Focus()
            End If
        Catch ex As Exception
            ShowPackingError(ex)
        Finally
            autoConfirmVisible = False
        End Try
    End Sub

    Private Sub CloseLevel(sender As Object, e As EventArgs)
        If Not levelButton.Enabled OrElse activeContainer Is Nothing Then Return
        Try
            Dim current = activeContainer.CurrentLevel
            If current Is Nothing Then Return
            ConnectionRecovery.SaveBeforeSend("CLOSE_LEVEL", activeContainer.Id,
                current.LevelNumber, "", "", SessionContext.UserId)
            PaSPackingData.CloseLevel(activeContainer.Id, current.LevelNumber)
            ConnectionRecovery.MarkDelivered()
            ResetVerification()
            RefreshContainer()
            scanStatus.Text = "Nivel " & current.LevelNumber & " cerrado."
        Catch ex As Exception
            ShowPackingError(ex)
        End Try
    End Sub

    Private Sub CompletePallet(sender As Object, e As EventArgs)
        If Not closePallet.Enabled OrElse activeContainer Is Nothing Then Return
        Try
            ConnectionRecovery.SaveBeforeSend("CLOSE_PALLET", activeContainer.Id,
                0, "", "", SessionContext.UserId)
            PaSPackingData.CloseContainer(activeContainer.Id)
            ConnectionRecovery.MarkDelivered()
            ResetVerification()
            RefreshContainer()
            Dim closedCode = activeContainer.Code
            Dim unit = PackageNoun()
            ResetAfterPalletClosed(closedCode)
            scanStatus.ForeColor = Color.DarkGreen
            scanStatus.Text = unit.ToUpperInvariant() & " " & closedCode &
                              " completado. Listo para el siguiente contenedor."
        Catch ex As Exception
            ShowPackingError(ex)
        End Try
    End Sub

    Private Sub ClosePartialPallet(sender As Object, e As EventArgs)
        If Not partialButton.Enabled OrElse activeContainer Is Nothing Then Return
        Try
            RefreshContainer()
            If activeContainer.Status <> "OPEN" OrElse activeContainer.PieceTotal <= 0 OrElse
               activeContainer.PieceTotal >= activeContainer.RequiredTotal Then
                Throw New InvalidOperationException("Se requiere un pallet ABIERTO, incompleto y con piezas.")
            End If
            Using dialog As New PalletActionAuthorizationForm(activeContainer, False)
                If dialog.ShowDialog(FindForm()) <> DialogResult.OK Then Return
            End Using
            ' La ejecución final ya fue confirmada de forma transaccional en CCS.
            ' No guardar CLOSE_PARTIAL en recuperación local: el procedimiento
            ' verifica las aprobaciones y no usa credenciales de una sola persona.
            ResetVerification()
            RefreshContainer()
            If activeContainer.Status <> "PARTIAL" Then
                Throw New InvalidOperationException("CCS no confirmó el cierre parcial.")
            End If
            Dim closedCode = activeContainer.Code
            Dim unit = PackageNoun()
            ResetAfterPalletClosed(closedCode)
            scanStatus.ForeColor = Color.DarkGreen
            scanStatus.Text = unit & " parcial " & closedCode & " cerrado con autorizaciones."
        Catch ex As Exception
            ShowPackingError(ex)
        End Try
    End Sub

    Private Sub CancelEmptyPallet(sender As Object, e As EventArgs)
        If Not cancelEmptyButton.Enabled OrElse activeContainer Is Nothing Then Return
        Try
            RefreshContainer()
            If activeContainer.Status <> "OPEN" OrElse
               activeContainer.PieceTotal <> 0 OrElse activeContainer.ClosedLevels <> 0 Then
                Throw New InvalidOperationException(
                    "Solo se puede cancelar un pallet ABIERTO sin piezas ni niveles cerrados.")
            End If
            Using dialog As New PalletActionAuthorizationForm(activeContainer, True)
                If dialog.ShowDialog(FindForm()) <> DialogResult.OK Then Return
            End Using
            ResetVerification()
            RefreshContainer()
            If activeContainer.Status <> "CANCELLED" Then
                Throw New InvalidOperationException("CCS no confirmó la cancelación del pallet.")
            End If
            Dim cancelledCode = activeContainer.Code
            ResetAfterPalletClosed(cancelledCode)
            scanStatus.ForeColor = Color.DarkGreen
            scanStatus.Text = "Pallet vacío " & cancelledCode & " cancelado con autorizaciones."
        Catch ex As Exception
            ShowPackingError(ex)
        End Try
    End Sub

    Private Sub ShowPackingError(ex As Exception)
        ' A SQL business rejection cannot be blindly retried. Keep its intent
        ' for human review; a connection timeout remains automatically recoverable.
        Dim sqlError = TryCast(ex, Microsoft.Data.SqlClient.SqlException)
        If sqlError IsNot Nothing AndAlso (sqlError.Number >= 50000 OrElse
                                           sqlError.Number = 2601 OrElse sqlError.Number = 2627) Then
            ConnectionRecovery.MarkBusinessRejected(ex.Message)
        End If
        If ConnectionRecovery.Pending() IsNot Nothing Then
            ResetVerification()
            recordButton.Enabled = False
            levelButton.Enabled = False
            closePallet.Enabled = False
            cancelEmptyButton.Enabled = False
            openButton.Enabled = False
            scanStatus.Text = "SQL action pending verification. Wait for connection recovery."
        End If
        scanStatus.ForeColor = Color.DarkRed
        scanStatus.Text = ex.Message
        MessageBox.Show(ex.Message, "PackAndShip", MessageBoxButtons.OK, MessageBoxIcon.Warning)
    End Sub

    Private Sub VerifyQrFormat()
        ResetVerification()
        SetQWallStatus("NOT VERIFIED")
        If Not verifyButton.Enabled Then
            UpdateScannerAvailability()
            Return
        End If
        Try
            ' Re-read global format immediately before every verification.
            Dim currentFormat = PalletIdSettings.Load()
            If Not currentFormat.IsValid(containerInput.Text) Then
                scanStatus.Text = "El formato del contenedor cambió en Configuración general."
                scanStatus.ForeColor = Color.DarkRed
                Return
            End If
            Dim selectedPart = TryCast(partPicker.SelectedItem, PaSPart)
            Dim previousRule = selectedRule
            Dim previousRuleId = If(previousRule Is Nothing, 0, previousRule.Id)
            Dim previousRuleDate = If(previousRule Is Nothing, DateTime.MinValue,
                                      previousRule.UpdatedAt)
            Dim validationProblem = RefreshSelectedModelReadiness(selectedPart)
            If validationProblem <> "" Then
                ConfigureScanMode()
                UpdateScannerAvailability()
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "El modelo ya no está listo: " & validationProblem
                Return
            End If
            If selectedRule.Id <> previousRuleId OrElse
               selectedRule.UpdatedAt <> previousRuleDate Then
                firstQr.Clear()
                secondQr.Clear()
                ConfigureScanMode()
                UpdateScannerAvailability()
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "La regla de escaneo cambió en CCS. Vuelve a escanear la pieza."
                Return
            End If
            Dim result = ScanFormatValidator.CheckScans(
                firstQr.Text, secondQr.Text, selectedRule, selectedFields, selectedPart)
            If selectedRule IsNot Nothing AndAlso selectedRule.ScanCount = 1 Then
                secondQr.Text = If(result.Valid, result.GeneratedClientCode, "")
            End If
            If Not result.Valid Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = result.Message
                Return
            End If

            ' Check the exact full SSI and Client strings saved by Q-Wall,
            ' not only the extracted numeric portion. This is read-only.
            Dim fullClientCode As String = If(selectedRule.ScanCount = 1,
                                              result.GeneratedClientCode, secondQr.Text.Trim())
            Dim ssiFullCode As String = firstQr.Text.Trim()
            If IsJohnDeereClientScan() Then
                ' Q-Wall is authoritative: find the exact existing frameSN
                ' for the scanned client QR. Never guess or generate the SSI.
                ssiFullCode = QWallPassValidator.ResolveSsiForClient(
                    selectedPart.Id, fullClientCode)
            End If
            Dim qwall = QWallPassValidator.Verify(selectedPart.Id, ssiFullCode, fullClientCode)
            If Not qwall.Verified Then
                SetQWallStatus("RECHAZADO")
                RejectPiece("QWALL_REJECT", qwall.Message, ssiFullCode, fullClientCode)
                Return
            End If

            ' El producto puede estar ya empacado en este mismo pallet o en otro.
            ' La restriccion UNIQUE(product_id) en SQL sigue siendo la ultima garantia.
            ' Multiple Q-Wall product IDs can represent the SAME physical
            ' piece. Check every matching SSI + Client pair, not only the
            ' product_id of the latest PASS inspection.
            Dim alreadyIn = RejectionAuthorizationData.FindPackedSerial(
                selectedPart.Id, ssiFullCode, fullClientCode)
            If alreadyIn <> "" Then
                Dim sameContainer = String.Equals(alreadyIn, activeContainer?.Code,
                                                  StringComparison.OrdinalIgnoreCase)
                RejectPiece(If(sameContainer, "DUPLICATE_SAME", "DUPLICATE_OTHER"),
                            If(sameContainer,
                               "La pieza ya esta registrada en ESTE MISMO CONTENEDOR: " & alreadyIn,
                               "La pieza ya esta registrada en OTRO CONTENEDOR: " & alreadyIn),
                            ssiFullCode, fullClientCode)
                Return
            End If

            SetQWallStatus("VERIFIED")
            verifiedSsi = ssiFullCode
            verifiedClient = fullClientCode
            verifiedScanInput = firstQr.Text.Trim()
            UpdatePackingButtons()
            If activeContainer Is Nothing Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "Q-Wall PASS confirmado. Abre o recupera el contenedor antes de registrar."
            ElseIf activeContainer.Status <> "OPEN" Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "Q-Wall PASS confirmado. Este contenedor está " & activeContainer.Status & "."
            ElseIf activeContainer.CurrentLevel Is Nothing Then
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "Q-Wall PASS confirmado. No hay nivel abierto disponible."
            ElseIf activeContainer.CurrentLevel.ScannedPieces >= activeContainer.CurrentLevel.RequiredPieces Then
                scanStatus.ForeColor = Color.FromArgb(145, 89, 10)
                scanStatus.Text = "Q-Wall PASS confirmado. Cierra el nivel completo antes de continuar."
            ElseIf recordButton.Enabled Then
                scanStatus.ForeColor = Color.DarkGreen
                scanStatus.Text = "Q-Wall PASS verificado. Registrando pieza en CCS."
            Else
                scanStatus.ForeColor = Color.DarkRed
                scanStatus.Text = "Q-Wall PASS confirmado, pero el registro no está disponible. Vuelve a cargar el contenedor."
            End If
        Catch ex As Exception
            scanStatus.ForeColor = Color.DarkRed
            scanStatus.Text = "Verification unavailable: " & ex.Message
        End Try
    End Sub


End Class
