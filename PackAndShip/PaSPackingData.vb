Imports System.Data
Imports System.Linq
Imports Microsoft.Data.SqlClient

Public NotInheritable Class PaSPackedPiece
    Public Property ProductId As Integer
    Public Property SsiCode As String = ""
    Public Property ClientCode As String = ""
    Public Property LevelNumber As Integer
    Public Property ScannedAt As DateTime
    Public Property ScannedByUserId As Integer
End Class

Public NotInheritable Class PaSPackedLevel
    Public Property LevelNumber As Integer
    Public Property RequiredPieces As Integer
    Public Property ScannedPieces As Integer
    Public Property Status As String = ""
    Public Property ClosedByUserId As Integer?
    Public Property ClosedAt As DateTime?
End Class

Public NotInheritable Class PaSPackedContainer
    Public Property Id As Integer
    Public Property Code As String = ""
    Public Property PartId As Integer
    Public Property Status As String = ""
    Public Property PackagingType As String = "PALLET"
    Public Property ClosedByUserId As Integer?
    Public Property ClosedAt As DateTime?
    Public Property Levels As New List(Of PaSPackedLevel)()
    Public Property Pieces As New List(Of PaSPackedPiece)()
    Public ReadOnly Property RequiredTotal As Integer
        Get
            Return Levels.Sum(Function(l) l.RequiredPieces)
        End Get
    End Property
    Public ReadOnly Property PieceTotal As Integer
        Get
            Return Levels.Sum(Function(l) l.ScannedPieces)
        End Get
    End Property
    Public ReadOnly Property ClosedLevels As Integer
        Get
            Return Levels.Where(Function(l) l.Status = "CLOSED").Count()
        End Get
    End Property
    Public ReadOnly Property CurrentLevel As PaSPackedLevel
        Get
            Return Levels.OrderBy(Function(l) l.LevelNumber).
                FirstOrDefault(Function(l) l.Status = "OPEN")
        End Get
    End Property
End Class

' All changes go through transactional SQL procedures, never direct INSERTs
' from WinForms. Container state is reloaded from SQL after each action.
Public NotInheritable Class PaSPackingData
    Private Sub New()
    End Sub

    Public Shared Function TransferPartial(sourceCode As String,
                                            destinationCode As String) As Integer
        Throw New NotSupportedException(
            "Las transferencias están deshabilitadas en esta versión de PackAndShip.")
    End Function

    Public Shared Function OpenContainer(code As String, partId As Integer) As Integer
        Using cn = PackAndShipData.CreateConnection()
            Using cmd As New SqlCommand(PaSDirectSql.OpenContainer, cn)
                cmd.Parameters.Add("@container_code", SqlDbType.VarChar, 18).Value = code.Trim()
                cmd.Parameters.Add("@pn_id", SqlDbType.Int).Value = partId
                cmd.Parameters.Add("@actor_user_id", SqlDbType.Int).Value = SessionContext.UserId
                Using reader = cmd.ExecuteReader()
                    If Not reader.Read() Then Throw New InvalidOperationException("OpenContainer returned no container.")
                    Return reader.GetInt32(reader.GetOrdinal("container_id"))
                End Using
            End Using
        End Using
    End Function

    Public Shared Function FindContainer(code As String) As PaSPackedContainer
        Using cn = PackAndShipData.CreateConnection()
            Using cmd As New SqlCommand(
                "SELECT c.container_id FROM dbo.ssi_PaS_Containers c WHERE c.container_code=@code", cn)
                cmd.Parameters.Add("@code", SqlDbType.VarChar, 18).Value = code.Trim()
                Dim found = cmd.ExecuteScalar()
                If found Is Nothing OrElse found Is DBNull.Value Then Return Nothing
                Return ReadContainer(Convert.ToInt32(found), cn)
            End Using
        End Using
    End Function

    Public Shared Function ReadContainer(id As Integer) As PaSPackedContainer
        Using cn = PackAndShipData.CreateConnection()
            Return ReadContainer(id, cn)
        End Using
    End Function

    Private Shared Function ReadContainer(id As Integer, cn As SqlConnection) As PaSPackedContainer
        Dim container As PaSPackedContainer = Nothing
        Using cmd As New SqlCommand(
            "SELECT c.container_id,c.container_code,c.status,cfg.pn_id,c.closed_by_user_id,c.closed_at, " &
            "COALESCE(pack.packaging_type, 'PALLET') " &
            "FROM dbo.ssi_PaS_Containers c " &
            "INNER JOIN dbo.ssi_PaS_PalletConfigurations cfg ON cfg.configuration_id=c.configuration_id " &
            "JOIN dbo.ssi_PartNumbers pn ON pn.pn_id=cfg.pn_id " &
            "LEFT JOIN dbo.ssi_PaS_BusinessUnitPackaging pack ON pack.bu_id=pn.bu_id " &
            "WHERE c.container_id=@id", cn)
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id
            Using reader = cmd.ExecuteReader()
                If reader.Read() Then
                    container = New PaSPackedContainer With {
                        .Id = reader.GetInt32(0),
                        .Code = reader.GetString(1),
                        .Status = reader.GetString(2),
                        .PartId = reader.GetInt32(3),
                        .PackagingType = reader.GetString(6),
                        .ClosedByUserId = If(reader.IsDBNull(4), CType(Nothing, Integer?),
                                             reader.GetInt32(4)),
                        .ClosedAt = If(reader.IsDBNull(5), CType(Nothing, DateTime?),
                                       reader.GetDateTime(5))
                    }
                End If
            End Using
        End Using
        If container Is Nothing Then Return Nothing

        Using cmd As New SqlCommand(
            "SELECT l.level_number,l.required_pieces,l.status,COUNT(p.container_piece_id) AS actual," &
            "l.closed_by_user_id,l.closed_at " &
            "FROM dbo.ssi_PaS_ContainerLevels l " &
            "LEFT JOIN dbo.ssi_PaS_ContainerPieces p ON p.container_level_id=l.container_level_id " &
            "WHERE l.container_id=@id " &
            "GROUP BY l.level_number,l.required_pieces,l.status,l.closed_by_user_id,l.closed_at " &
            "ORDER BY l.level_number", cn)
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id
            Using reader = cmd.ExecuteReader()
                While reader.Read()
                    container.Levels.Add(New PaSPackedLevel With {
                        .LevelNumber = reader.GetInt32(0),
                        .RequiredPieces = reader.GetInt32(1),
                        .Status = reader.GetString(2),
                        .ScannedPieces = reader.GetInt32(3),
                        .ClosedByUserId = If(reader.IsDBNull(4), CType(Nothing, Integer?),
                                             reader.GetInt32(4)),
                        .ClosedAt = If(reader.IsDBNull(5), CType(Nothing, DateTime?),
                                       reader.GetDateTime(5))
                    })
                End While
            End Using
        End Using
        Using cmd As New SqlCommand(
            "SELECT p.product_id,l.level_number,q.frameSN,q.fpcaSN,p.scanned_at,p.scanned_by_user_id " &
            "FROM dbo.ssi_PaS_ContainerPieces p " &
            "INNER JOIN dbo.ssi_PaS_ContainerLevels l ON l.container_level_id=p.container_level_id " &
            "INNER JOIN dbo.ssi_Products q ON q.product_id=p.product_id " &
            "WHERE l.container_id=@id ORDER BY p.scanned_at DESC,p.container_piece_id DESC", cn)
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id
            Using reader = cmd.ExecuteReader()
                While reader.Read()
                    container.Pieces.Add(New PaSPackedPiece With {
                        .ProductId = reader.GetInt32(0),
                        .LevelNumber = reader.GetInt32(1),
                        .SsiCode = reader.GetString(2),
                        .ClientCode = reader.GetString(3),
                        .ScannedAt = reader.GetDateTime(4),
                        .ScannedByUserId = reader.GetInt32(5)
                    })
                End While
            End Using
        End Using
        Return container
    End Function

    Public Shared Sub AddPiece(containerId As Integer, levelNumber As Integer,
                               ssiCode As String, clientCode As String)
        Using cn = PackAndShipData.CreateConnection()
            Using cmd As New SqlCommand(PaSDirectSql.AddPiece, cn)
                cmd.Parameters.Add("@container_id", SqlDbType.Int).Value = containerId
                cmd.Parameters.Add("@level_number", SqlDbType.Int).Value = levelNumber
                cmd.Parameters.Add("@ssi_full_code", SqlDbType.NVarChar, 200).Value = ssiCode.Trim()
                cmd.Parameters.Add("@client_full_code", SqlDbType.NVarChar, 200).Value = clientCode.Trim()
                cmd.Parameters.Add("@actor_user_id", SqlDbType.Int).Value = SessionContext.UserId
                cmd.ExecuteNonQuery()
            End Using
        End Using
    End Sub

    Public Shared Sub CloseLevel(containerId As Integer, levelNumber As Integer)
        Using cn = PackAndShipData.CreateConnection()
            Using cmd As New SqlCommand(PaSDirectSql.CloseLevel, cn)
                cmd.Parameters.Add("@container_id", SqlDbType.Int).Value = containerId
                cmd.Parameters.Add("@level_number", SqlDbType.Int).Value = levelNumber
                cmd.Parameters.Add("@actor_user_id", SqlDbType.Int).Value = SessionContext.UserId
                cmd.ExecuteNonQuery()
            End Using
        End Using
    End Sub

    ' Se conserva la firma para código heredado; impedir cualquier bypass de tres aprobaciones.
    Public Shared Sub CancelEmptyPallet(containerId As Integer, authorizedBy As Integer,
                                        barcode As String, password As String, reason As String)
        Throw New NotSupportedException(
            "Utiliza las autorizaciones por departamento antes de cancelar el pallet.")
    End Sub

    Public Shared Sub ClosePartialContainer(containerId As Integer,
                                             authorizedBy As Integer, barcode As String,
                                             password As String, reason As String)
        Throw New NotSupportedException(
            "Utiliza las autorizaciones por departamento antes de cerrar el pallet parcial.")
    End Sub

    Public Shared Sub CloseContainer(containerId As Integer)
        Using cn = PackAndShipData.CreateConnection()
            Using cmd As New SqlCommand(PaSDirectSql.CloseContainer, cn)
                cmd.Parameters.Add("@container_id", SqlDbType.Int).Value = containerId
                cmd.Parameters.Add("@actor_user_id", SqlDbType.Int).Value = SessionContext.UserId
                cmd.ExecuteNonQuery()
            End Using
        End Using
    End Sub
End Class
