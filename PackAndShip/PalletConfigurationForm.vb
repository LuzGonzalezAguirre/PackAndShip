Imports System.Drawing
Imports System.Linq
Imports System.Windows.Forms

Public Class PalletConfigurationForm
    Inherits Form

    Private ReadOnly navy As Color = Color.FromArgb(31, 78, 121)















    Private ReadOnly quantityInputs As New List(Of NumericUpDown)()
    Private parts As New List(Of PaSPart)()
    Private selectedPart As PaSPart
    Private isLoading As Boolean
    Private ReadOnly packagingCaption As New Label With {
        .Text = "Tipo de empaque del cliente", .Location = New Point(15, 198),
        .Size = New Size(340, 23)
    }
    Private ReadOnly packagingPicker As New ComboBox With {
        .DropDownStyle = ComboBoxStyle.DropDownList,
        .Location = New Point(15, 222), .Size = New Size(355, 32)
    }
    Private ReadOnly savePackagingButton As New Button With {
        .Text = "Guardar tipo de empaque",
        .Location = New Point(15, 262), .Size = New Size(355, 39)
    }

    Public Sub New()
        InitializeComponent()
        packagingPicker.Items.AddRange(New Object() {"Pallet", "Caja"})
        browser.Controls.Add(packagingCaption)
        browser.Controls.Add(packagingPicker)
        browser.Controls.Add(savePackagingButton)
        StyleButton(savePackagingButton)
        BindEvents()
        EnableEditor(False)
        RefreshPackagingType()
        AddHandler Shown, Sub() LoadParts()
    End Sub

    Private Sub BindEvents()
        AddHandler searchBox.TextChanged, Sub() FilterParts()
        AddHandler buPicker.SelectedIndexChanged, AddressOf CustomerChanged
        AddHandler savePackagingButton.Click, AddressOf SaveCustomerPackagingType
        AddHandler partsList.SelectedIndexChanged, AddressOf PartSelected
        AddHandler refreshButton.Click, Sub() LoadParts()
        AddHandler distributeButton.Click, AddressOf GenerateLevels
        AddHandler addLevelButton.Click, Sub() AddLevel(1)
        AddHandler saveButton.Click, AddressOf SaveConfiguration
        AddHandler levelsPanel.Resize, Sub() ResizeRows()
    End Sub

    Private Sub CustomerChanged(sender As Object, e As EventArgs)
        If isLoading Then Return
        FilterParts()
        RefreshPackagingType()
    End Sub

    Private Sub RefreshPackagingType()
        Dim customer = TryCast(buPicker.SelectedItem, BusinessUnit)
        Dim enabled = customer IsNot Nothing AndAlso customer.Id > 0
        packagingPicker.Enabled = enabled
        savePackagingButton.Enabled = enabled AndAlso SessionContext.CanModifySetup
        If Not enabled Then
            packagingPicker.SelectedIndex = -1
            Return
        End If
        Dim part = parts.FirstOrDefault(Function(x) x.BusinessUnitId.HasValue AndAlso
                                                   x.BusinessUnitId.Value = customer.Id)
        packagingPicker.SelectedIndex =
            If(part IsNot Nothing AndAlso part.PackagingType = "BOX", 1, 0)
    End Sub

    Private Sub SaveCustomerPackagingType(sender As Object, e As EventArgs)
        Dim customer = TryCast(buPicker.SelectedItem, BusinessUnit)
        If customer Is Nothing OrElse customer.Id <= 0 Then Return
        Dim kind = If(packagingPicker.SelectedIndex = 1, "BOX", "PALLET")
        Try
            PalletConfigurationData.SaveBusinessUnitPackagingType(customer.Id, kind)
            LoadParts()
            MessageBox.Show("Tipo de empaque del cliente guardado: " &
                            If(kind = "BOX", "Caja", "Pallet") & ".",
                            "Configuración", MessageBoxButtons.OK, MessageBoxIcon.Information)
        Catch ex As Exception
            MessageBox.Show(ex.Message, "No se pudo guardar el tipo de empaque",
                            MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Sub StyleButton(button As Button)
        button.FlatStyle = FlatStyle.Flat
        button.BackColor = navy
        button.ForeColor = Color.White
        button.FlatAppearance.BorderSize = 0
    End Sub

    Private Sub LoadParts()
        Try
            Dim selectedId = If(selectedPart Is Nothing, 0, selectedPart.Id)
            isLoading = True
            parts = PalletConfigurationData.GetParts()
            Dim customers = parts.
                Where(Function(p) p.BusinessUnitId.HasValue).
                GroupBy(Function(p) p.BusinessUnitId.Value).
                Select(Function(g) New BusinessUnit With {.Id = g.Key, .Name = g.First().BusinessUnit}).
                OrderBy(Function(b) b.Name).ToList()
            customers.Insert(0, New BusinessUnit With {.Id = 0, .Name = "Todos los clientes"})
            Dim selectedCustomerId As Integer = SessionContext.BusinessUnitId
            Dim previousCustomer = TryCast(buPicker.SelectedItem, BusinessUnit)
            If previousCustomer IsNot Nothing Then
                selectedCustomerId = previousCustomer.Id
            End If
            buPicker.DataSource = customers
            buPicker.DisplayMember = "Name"
            buPicker.ValueMember = "Id"
            Dim customerIndex = customers.FindIndex(Function(b) b.Id = selectedCustomerId)
            buPicker.SelectedIndex = If(customerIndex >= 0, customerIndex, 0)
            isLoading = False
            FilterParts(selectedId)
            RefreshPackagingType()
        Catch ex As Exception
            isLoading = False
            MessageBox.Show(ex.Message, "No se pudo cargar el catálogo de partes",
                            MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Sub FilterParts(Optional preferredPartId As Integer = 0)
        If isLoading Then Return
        Dim query = searchBox.Text.Trim()
        Dim selectedBu = TryCast(buPicker.SelectedItem, BusinessUnit)
        Dim buId = If(selectedBu Is Nothing, 0, selectedBu.Id)
        Dim options = parts.Where(Function(p) (buId = 0 OrElse p.BusinessUnitId = buId) AndAlso
            (query = "" OrElse p.Number.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 OrElse
             p.ClientNumber.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)).
            ToList()
        isLoading = True
        partsList.DataSource = Nothing
        partsList.DataSource = options
        partsList.DisplayMember = "DisplayName"
        partsList.ClearSelected()
        If preferredPartId > 0 Then
            Dim index = options.FindIndex(Function(p) p.Id = preferredPartId)
            If index >= 0 Then partsList.SelectedIndex = index
        End If
        isLoading = False
        If partsList.SelectedItem IsNot Nothing Then
            LoadSelectedPart()
        Else
            selectedPart = Nothing
            titleLabel.Text = "Selecciona un número de parte"
            statusLabel.Text = options.Count & " partes coincidentes"
            ClearLevels()
            EnableEditor(False)
        End If
    End Sub

    Private Sub PartSelected(sender As Object, e As EventArgs)
        If Not isLoading Then LoadSelectedPart()
    End Sub

    Private Sub LoadSelectedPart()
        selectedPart = TryCast(partsList.SelectedItem, PaSPart)
        If selectedPart Is Nothing Then
            EnableEditor(False)
            Return
        End If
        Try
            Dim config = PalletConfigurationData.GetConfiguration(selectedPart.Id)
            ClearLevels()
            titleLabel.Text = selectedPart.DisplayName
            statusLabel.Text = selectedPart.BusinessUnit
            Dim typeLabel = If(selectedPart.PackagingType = "BOX", "Caja", "Pallet")
            If config Is Nothing Then
                statusLabel.Text = selectedPart.BusinessUnit & " • " & typeLabel & " • Configuración nueva"
                activeCheck.Checked = True
                AddLevel(1)
            Else
                statusLabel.Text = selectedPart.BusinessUnit & " • " & typeLabel & " • Configuración existente"
                activeCheck.Checked = config.IsActive
                For Each quantity In config.Levels
                    AddLevel(quantity)
                Next
                If config.Levels.Count = 0 Then
                    statusLabel.Text = "La configuración existente no tiene niveles; corrige antes de guardar."
                End If
                If config.Levels.Sum(Function(x) CLng(x)) <> CLng(config.TotalPieces) Then
                    statusLabel.Text = "Advertencia: el total guardado no coincide con los niveles."
                End If
            End If
            levelCountInput.Value = Math.Max(1, Math.Min(1000, quantityInputs.Count))
            If quantityInputs.Count > 0 Then piecesPerLevelInput.Value = quantityInputs(0).Value
            EnableEditor(True)
        Catch ex As Exception
            EnableEditor(False)
            MessageBox.Show(ex.Message, "No se pudo cargar la configuración del pallet",
                            MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Sub EnableEditor(enabled As Boolean)
        addLevelButton.Enabled = enabled
        distributeButton.Enabled = enabled
        levelCountInput.Enabled = enabled
        piecesPerLevelInput.Enabled = enabled
        saveButton.Enabled = enabled
        activeCheck.Enabled = enabled
        levelsPanel.Enabled = enabled
    End Sub

    Private Sub GenerateLevels(sender As Object, e As EventArgs)
        If selectedPart Is Nothing Then
            MessageBox.Show("Primero selecciona un número de parte.")
            Return
        End If
        Dim numberOfLevels = CInt(levelCountInput.Value)
        Dim pieces = CInt(piecesPerLevelInput.Value)
        If CLng(numberOfLevels) * CLng(pieces) > Integer.MaxValue Then
            MessageBox.Show("El total supera el máximo permitido.",
                            "Configuración inválida", MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End If
        If quantityInputs.Count > 0 AndAlso
           MessageBox.Show("¿Reemplazar los niveles mostrados? Se perderán los cambios sin guardar.",
                           "Generar niveles", MessageBoxButtons.YesNo,
                           MessageBoxIcon.Question) <> DialogResult.Yes Then
            Return
        End If
        levelsPanel.SuspendLayout()
        Try
            ClearLevels()
            For i As Integer = 1 To numberOfLevels
                AddLevel(pieces)
            Next
        Finally
            levelsPanel.ResumeLayout()
        End Try
        UpdateTotals()
    End Sub

    Private Sub ClearLevels()
        While levelsPanel.Controls.Count > 0
            Dim child = levelsPanel.Controls(0)
            levelsPanel.Controls.RemoveAt(0)
            child.Dispose()
        End While
        quantityInputs.Clear()
        UpdateTotals()
    End Sub

    Private Sub AddLevel(amount As Integer)
        Dim row As New Panel With {
            .Height = 68, .Width = Math.Max(400, levelsPanel.ClientSize.Width - 28),
            .BackColor = Color.White, .Margin = New Padding(0, 0, 0, 8)
        }
        Dim levelTitle As New Label With {
            .Text = "Nivel " & (quantityInputs.Count + 1),
            .Font = New Font("Segoe UI", 12, FontStyle.Bold),
            .ForeColor = navy, .Location = New Point(15, 17), .Size = New Size(120, 35)
        }
        Dim countText As New Label With {
            .Text = "Piezas requeridas:", .Location = New Point(145, 23),
            .AutoSize = True
        }
        Dim input As New NumericUpDown With {
            .Minimum = 1, .Maximum = Integer.MaxValue, .Value = amount,
            .TextAlign = HorizontalAlignment.Center,
            .Location = New Point(290, 17), .Width = 115
        }
        AddHandler input.ValueChanged, Sub() UpdateTotals()
        Dim remove As New Button With {
            .Text = "Eliminar", .Size = New Size(100, 34),
            .Location = New Point(430, 16), .Tag = input
        }
        AddHandler remove.Click, Sub()
                                     If quantityInputs.Count <= 1 Then
                                         MessageBox.Show("El empaque necesita al menos un nivel.")
                                         Return
                                     End If
                                     quantityInputs.Remove(input)
                                     levelsPanel.Controls.Remove(row)
                                     row.Dispose()
                                     RenumberLevels()
                                     UpdateTotals()
                                 End Sub
        row.Controls.AddRange(New Control() {levelTitle, countText, input, remove})
        quantityInputs.Add(input)
        levelsPanel.Controls.Add(row)
        ResizeRows()
        UpdateTotals()
    End Sub

    Private Sub RenumberLevels()
        For i = 0 To levelsPanel.Controls.Count - 1
            Dim row = DirectCast(levelsPanel.Controls(i), Panel)
            DirectCast(row.Controls(0), Label).Text = "Nivel " & (i + 1)
        Next
    End Sub

    Private Sub ResizeRows()
        For Each row As Control In levelsPanel.Controls
            row.Width = Math.Max(540, levelsPanel.ClientSize.Width - 28)
        Next
    End Sub

    Private Sub UpdateTotals()
        countLabel.Text = quantityInputs.Count & " niveles"
        Dim pieces As Long = quantityInputs.Sum(Function(n) CLng(n.Value))
        totalLabel.Text = "Total: " & pieces & " piezas"
        saveButton.Enabled = selectedPart IsNot Nothing AndAlso
                             quantityInputs.Count > 0 AndAlso pieces <= Integer.MaxValue
    End Sub

    Private Sub SaveConfiguration(sender As Object, e As EventArgs)
        If selectedPart Is Nothing Then
            MessageBox.Show("Primero selecciona un número de parte.")
            Return
        End If
        Dim quantities = quantityInputs.Select(Function(input) CInt(input.Value)).ToList()
        Try
            PalletConfigurationData.SaveConfiguration(selectedPart.Id, quantities, activeCheck.Checked)
            MessageBox.Show("Configuración de empaque guardada correctamente.",
                            "Guardado", MessageBoxButtons.OK, MessageBoxIcon.Information)
            Dim currentPartId = selectedPart.Id
            LoadParts()
            FilterParts(currentPartId)
        Catch ex As Exception
            MessageBox.Show(ex.Message, "No se pudo guardar la configuración",
                            MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub
End Class
