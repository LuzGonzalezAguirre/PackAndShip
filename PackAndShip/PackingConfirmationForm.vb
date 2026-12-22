Imports System.Drawing
Imports System.Windows.Forms

' Layout belongs to PackingConfirmationForm.Designer.vb.
Public NotInheritable Partial Class PackingConfirmationForm
    Inherits Form

    Public Sub New()
        InitializeComponent()
    End Sub

    Public Sub New(code As String, level As Integer, levels As Integer,
                   count As Integer, isFinal As Boolean,
                   Optional packagingType As String = "PALLET")
        Me.New()
        Dim accent As System.Drawing.Color =
            If(isFinal, Color.FromArgb(28, 113, 83), PaSTheme.Navy)
        Dim isBox = String.Equals(packagingType, "BOX", StringComparison.OrdinalIgnoreCase)
        Dim unit = If(isBox, "caja", "pallet")
        Dim article = If(isBox, "la caja", "el pallet")
        Me.Text = If(isFinal, "Finalizar " & unit, "Confirmar nivel completo")
        band.BackColor = accent
        number.ForeColor = accent
        heading.Text = If(isFinal, If(isBox, "CAJA LISTA PARA CERRAR", "PALLET LISTO PARA CERRAR"),
                          "NIVEL LISTO PARA CERRAR")
        symbol.Text = If(isFinal, "✓", "▣")
        codeLabel.Text = unit.ToUpperInvariant() & "  " & code
        number.Text = count & " / " & count
        message.Text = If(isFinal,
            "Último nivel " & level & " of " & levels & " está completo." & Environment.NewLine &
            "¿Todas las piezas están empacadas físicamente? Confirma para cerrar el nivel y " & article & ".",
            "Nivel " & level & " of " & levels & " está completo." & Environment.NewLine &
            "¿Todas las piezas están empacadas físicamente? Confirma para abrir el siguiente nivel.")
        yesButton.Text = If(isFinal, If(isBox, "SÍ — COMPLETAR CAJA", "SÍ — COMPLETAR PALLET"),
                            "SÍ — SIGUIENTE NIVEL")
        yesButton.BackColor = accent
    End Sub
End Class
