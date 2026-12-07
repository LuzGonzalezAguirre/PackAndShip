-- 026_pallet_recovery_and_repeat_partial.sql
-- CCS / PackAndShip phase 1. Run ONCE in staging before deploying the new WinForms binary.
-- This migration preserves existing containers, pieces, authorizations and audit history.
USE CCS;
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @ddl NVARCHAR(MAX);

    IF OBJECT_ID(N'dbo.ssi_PaS_PartialClosures', N'U') IS NULL
       OR OBJECT_ID(N'dbo.ssi_PaS_EmptyPalletCancellations', N'U') IS NULL
       OR OBJECT_ID(N'dbo.ssi_PaS_PalletActionRequests', N'U') IS NULL
       OR OBJECT_ID(N'dbo.ssi_PaS_PackingAudit', N'U') IS NULL
        THROW 52600, 'Install previous PackAndShip migrations through 022 first.', 1;

    -- A pallet can be partially closed, reopened and partially closed again.
    -- Do not drop historical partial-close rows or change their container_id.
    IF COL_LENGTH(N'dbo.ssi_PaS_PartialClosures', N'partial_closure_id') IS NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.foreign_keys
                   WHERE referenced_object_id=OBJECT_ID(N'dbo.ssi_PaS_PartialClosures'))
            THROW 52601, 'Unexpected FK references PartialClosures; review before migrating.', 1;
        DECLARE @partialPk SYSNAME;
        SELECT @partialPk=kc.name
        FROM sys.key_constraints kc
        WHERE kc.parent_object_id=OBJECT_ID(N'dbo.ssi_PaS_PartialClosures')
          AND kc.type='PK';
        IF @partialPk IS NULL THROW 52602, 'PartialClosures PK not found.', 1;
        ALTER TABLE dbo.ssi_PaS_PartialClosures
            ADD partial_closure_id BIGINT IDENTITY(1,1) NOT NULL;
        SET @ddl = N'ALTER TABLE dbo.ssi_PaS_PartialClosures DROP CONSTRAINT ' + QUOTENAME(@partialPk) + N';';
        EXEC sys.sp_executesql @ddl;
        EXEC sys.sp_executesql
            N'ALTER TABLE dbo.ssi_PaS_PartialClosures ADD CONSTRAINT PK_ssi_PaS_PartialClosures_History PRIMARY KEY (partial_closure_id);';
    END;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE object_id=OBJECT_ID(N'dbo.ssi_PaS_PartialClosures')
                     AND name=N'IX_ssi_PaS_PartialClosures_History')
        EXEC sys.sp_executesql
            N'CREATE INDEX IX_ssi_PaS_PartialClosures_History ON dbo.ssi_PaS_PartialClosures(container_id, authorized_at DESC, partial_closure_id DESC);';

    -- A corrected empty pallet may legitimately be cancelled again later.
    IF COL_LENGTH(N'dbo.ssi_PaS_EmptyPalletCancellations', N'cancellation_id') IS NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.foreign_keys
                   WHERE referenced_object_id=OBJECT_ID(N'dbo.ssi_PaS_EmptyPalletCancellations'))
            THROW 52603, 'Unexpected FK references EmptyPalletCancellations.', 1;
        DECLARE @cancelPk SYSNAME;
        SELECT @cancelPk=kc.name
        FROM sys.key_constraints kc
        WHERE kc.parent_object_id=OBJECT_ID(N'dbo.ssi_PaS_EmptyPalletCancellations')
          AND kc.type='PK';
        IF @cancelPk IS NULL THROW 52604, 'EmptyPalletCancellations PK not found.', 1;
        ALTER TABLE dbo.ssi_PaS_EmptyPalletCancellations
            ADD cancellation_id BIGINT IDENTITY(1,1) NOT NULL;
        SET @ddl = N'ALTER TABLE dbo.ssi_PaS_EmptyPalletCancellations DROP CONSTRAINT ' + QUOTENAME(@cancelPk) + N';';
        EXEC sys.sp_executesql @ddl;
        EXEC sys.sp_executesql
            N'ALTER TABLE dbo.ssi_PaS_EmptyPalletCancellations ADD CONSTRAINT PK_ssi_PaS_EmptyPalletCancellations_History PRIMARY KEY (cancellation_id);';
    END;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes
                   WHERE object_id=OBJECT_ID(N'dbo.ssi_PaS_EmptyPalletCancellations')
                     AND name=N'IX_ssi_PaS_EmptyPalletCancellations_History')
        EXEC sys.sp_executesql
            N'CREATE INDEX IX_ssi_PaS_EmptyPalletCancellations_History ON dbo.ssi_PaS_EmptyPalletCancellations(container_id, cancelled_at DESC, cancellation_id DESC);';

    IF COL_LENGTH(N'dbo.ssi_PaS_PalletActionRequests', N'target_pn_id') IS NULL
    BEGIN
        ALTER TABLE dbo.ssi_PaS_PalletActionRequests ADD target_pn_id INT NULL;
        EXEC sys.sp_executesql
            N'ALTER TABLE dbo.ssi_PaS_PalletActionRequests ADD CONSTRAINT FK_ssi_PaS_Action_TargetPart FOREIGN KEY (target_pn_id) REFERENCES dbo.ssi_PartNumbers(pn_id);';
    END;

    -- Extend the existing CHECK (originally created inline with a generated name).
    DECLARE @actionCheck SYSNAME, @checkCount INT;
    SELECT @checkCount=COUNT(*), @actionCheck=MAX(name)
    FROM sys.check_constraints
    WHERE parent_object_id=OBJECT_ID(N'dbo.ssi_PaS_PalletActionRequests')
      AND definition LIKE '%CLOSE_PARTIAL%'
      AND definition LIKE '%CANCEL_EMPTY%';
    IF @checkCount <> 1 THROW 52605, 'Expected exactly one action-type CHECK constraint.', 1;
    SET @ddl = N'ALTER TABLE dbo.ssi_PaS_PalletActionRequests DROP CONSTRAINT ' + QUOTENAME(@actionCheck) + N';';
    EXEC sys.sp_executesql @ddl;
    ALTER TABLE dbo.ssi_PaS_PalletActionRequests
        ADD CONSTRAINT CK_ssi_PaS_ActionRequests_Type
            CHECK (action_type IN ('CLOSE_PARTIAL','CANCEL_EMPTY',
                                   'REOPEN_PARTIAL','CORRECT_EMPTY_MODEL'));

    ALTER TABLE dbo.ssi_PaS_PackingAudit DROP CONSTRAINT CK_ssi_PaS_PackingAudit_Event;
    ALTER TABLE dbo.ssi_PaS_PackingAudit ADD CONSTRAINT CK_ssi_PaS_PackingAudit_Event
        CHECK (event_type IN (
            'OPEN_CONTAINER','ADD_PIECE','REMOVE_PIECE',
            'CLOSE_LEVEL','CLOSE_CONTAINER','CANCEL_CONTAINER',
            'CLOSE_PARTIAL','TRANSFER_OUT','TRANSFER_IN',
            'REOPEN_PARTIAL','CORRECT_EMPTY_MODEL'
        ));

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Recovery actions use the same department requirements and authenticated
-- approvals as ordinary pallet actions. Each reopening requires NEW approvals.
CREATE OR ALTER PROCEDURE dbo.ssi_PaS_BeginRecoveryAction
    @container_id INT,
    @action_type VARCHAR(20),
    @packing_user_id INT,
    @reason NVARCHAR(500),
    @target_pn_id INT = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    DECLARE @note NVARCHAR(500)=LTRIM(RTRIM(ISNULL(@reason,N'')));
    DECLARE @id BIGINT, @status VARCHAR(12), @part INT;
    BEGIN TRY
        BEGIN TRANSACTION;
        IF @action_type NOT IN ('REOPEN_PARTIAL','CORRECT_EMPTY_MODEL')
            THROW 52610, 'Unsupported recovery action.', 1;
        IF LEN(@note)<10 THROW 52611, 'Reason must contain at least 10 characters.', 1;
        IF NOT EXISTS(SELECT 1 FROM dbo.ssi_PaS_Users
                      WHERE user_id=@packing_user_id AND is_active=1)
            THROW 52612, 'Active packing user required.', 1;

        SELECT @status=c.status, @part=cfg.pn_id
        FROM dbo.ssi_PaS_Containers c WITH(UPDLOCK,HOLDLOCK)
        JOIN dbo.ssi_PaS_PalletConfigurations cfg ON cfg.configuration_id=c.configuration_id
        WHERE c.container_id=@container_id;
        IF @status IS NULL THROW 52613, 'Pallet not found.', 1;
        IF (@action_type='REOPEN_PARTIAL' AND @status<>'PARTIAL')
           OR (@action_type='CORRECT_EMPTY_MODEL' AND @status<>'CANCELLED')
            THROW 52614, 'Pallet is not in the required status.', 1;
        IF @action_type='REOPEN_PARTIAL' AND @target_pn_id IS NOT NULL
            THROW 52615, 'Reopen does not accept a new model.', 1;
        IF @action_type='CORRECT_EMPTY_MODEL' AND (
               @target_pn_id IS NULL OR @target_pn_id=@part OR NOT EXISTS(
                   SELECT 1 FROM dbo.ssi_PaS_PalletConfigurations n
                   JOIN dbo.ssi_PartNumbers newpn ON newpn.pn_id=n.pn_id
                   JOIN dbo.ssi_PartNumbers oldpn ON oldpn.pn_id=@part
                   WHERE n.pn_id=@target_pn_id AND n.is_active=1
                     AND newpn.bu_id=oldpn.bu_id
               )
           )
            THROW 52616, 'Choose a different active model in the same BU.', 1;
        IF EXISTS (SELECT 1 FROM dbo.ssi_PaS_ScanRejections
                   WHERE container_id=@container_id AND status='BLOCKED')
            THROW 52617, 'Resolve blocked quality rejections first.', 1;
        IF EXISTS (SELECT 1 FROM dbo.ssi_PaS_PalletTransfers
                   WHERE source_container_id=@container_id OR destination_container_id=@container_id)
            THROW 52618, 'Transferred pallets cannot be recovered.', 1;

        SELECT @id=request_id FROM dbo.ssi_PaS_PalletActionRequests WITH(UPDLOCK,HOLDLOCK)
        WHERE container_id=@container_id AND status='PENDING';
        IF @id IS NOT NULL
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM dbo.ssi_PaS_PalletActionRequests
                WHERE request_id=@id AND action_type=@action_type
                  AND requested_by_user_id=@packing_user_id
                  AND reason=@note
                  AND ((@target_pn_id IS NULL AND target_pn_id IS NULL)
                    OR target_pn_id=@target_pn_id))
                THROW 52619, 'A different pending pallet action already exists.', 1;
        END
        ELSE
        BEGIN
            IF NOT EXISTS(SELECT 1 FROM dbo.ssi_PaS_RejectionDepartments WHERE is_required=1)
                THROW 52620, 'At least one required approval department is needed.', 1;
            IF EXISTS(SELECT 1 FROM dbo.ssi_PaS_RejectionDepartments d
                      WHERE d.is_required=1 AND NOT EXISTS(
                          SELECT 1 FROM dbo.ssi_PaS_RejectionDepartmentRoles r
                          WHERE r.department_id=d.department_id))
                THROW 52621, 'A required department has no authorized roles.', 1;
            INSERT dbo.ssi_PaS_PalletActionRequests
                (container_id, action_type, requested_by_user_id, reason, target_pn_id)
            VALUES (@container_id, @action_type, @packing_user_id, @note, @target_pn_id);
            SET @id=CONVERT(BIGINT,SCOPE_IDENTITY());
            INSERT dbo.ssi_PaS_PalletActionRequirements(request_id,department_id)
            SELECT @id,department_id FROM dbo.ssi_PaS_RejectionDepartments WHERE is_required=1;
        END;
        COMMIT TRANSACTION;
        SELECT @id AS request_id;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH
END;
GO

CREATE OR ALTER PROCEDURE dbo.ssi_PaS_CompleteRecoveryAction
    @request_id BIGINT,
    @packing_user_id INT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    DECLARE @container INT, @action VARCHAR(20), @reason NVARCHAR(500), @target INT;
    DECLARE @status VARCHAR(12), @currentPart INT, @currentBU INT, @newBU INT;
    DECLARE @newConfig INT, @newTotal INT, @levels INT, @actual INT, @required INT;
    DECLARE @authorizer INT, @code VARCHAR(18), @oldNumber VARCHAR(50), @newNumber VARCHAR(50);
    BEGIN TRY
        BEGIN TRANSACTION;

        SELECT @container=container_id, @action=action_type, @reason=reason, @target=target_pn_id
        FROM dbo.ssi_PaS_PalletActionRequests WITH(UPDLOCK,HOLDLOCK)
        WHERE request_id=@request_id AND requested_by_user_id=@packing_user_id AND status='PENDING';
        IF @container IS NULL OR @action NOT IN ('REOPEN_PARTIAL','CORRECT_EMPTY_MODEL')
            THROW 52630, 'Recovery request not pending or belongs to another user.', 1;
        IF NOT EXISTS(SELECT 1 FROM dbo.ssi_PaS_Users WHERE user_id=@packing_user_id AND is_active=1)
            THROW 52631, 'Inactive packing user.', 1;

        SELECT @status=c.status, @code=c.container_code,
               @currentPart=cfg.pn_id, @currentBU=pn.bu_id, @oldNumber=pn.ssiPN
        FROM dbo.ssi_PaS_Containers c WITH(UPDLOCK,HOLDLOCK)
        JOIN dbo.ssi_PaS_PalletConfigurations cfg ON cfg.configuration_id=c.configuration_id
        JOIN dbo.ssi_PartNumbers pn ON pn.pn_id=cfg.pn_id
        WHERE c.container_id=@container;
        IF @status IS NULL THROW 52632, 'Pallet not found.', 1;
        IF EXISTS(SELECT 1 FROM dbo.ssi_PaS_ScanRejections
                  WHERE container_id=@container AND status='BLOCKED')
            THROW 52633, 'Pallet has blocked rejections.', 1;
        IF EXISTS(SELECT 1 FROM dbo.ssi_PaS_PalletTransfers
                  WHERE source_container_id=@container OR destination_container_id=@container)
            THROW 52634, 'Pallet was transferred.', 1;

        IF NOT EXISTS(SELECT 1 FROM dbo.ssi_PaS_PalletActionRequirements
                      WHERE request_id=@request_id)
            THROW 52635, 'No approval departments configured on request.', 1;
        IF EXISTS(SELECT 1 FROM dbo.ssi_PaS_PalletActionRequirements rr
                  WHERE rr.request_id=@request_id AND NOT EXISTS(
                      SELECT 1 FROM dbo.ssi_PaS_PalletActionApprovals a
                      WHERE a.request_id=rr.request_id AND a.department_id=rr.department_id))
            THROW 52636, 'Missing department approvals.', 1;
        SELECT TOP(1) @authorizer=authorized_by_user_id
        FROM dbo.ssi_PaS_PalletActionApprovals
        WHERE request_id=@request_id ORDER BY department_id;
        IF @authorizer IS NULL THROW 52637, 'No independent authorizer.', 1;

        SELECT @levels=COUNT(*), @required=SUM(required_pieces)
        FROM dbo.ssi_PaS_ContainerLevels WITH(UPDLOCK,HOLDLOCK)
        WHERE container_id=@container;
        SELECT @actual=COUNT(*) FROM dbo.ssi_PaS_ContainerPieces p WITH(UPDLOCK,HOLDLOCK)
        JOIN dbo.ssi_PaS_ContainerLevels l WITH(UPDLOCK,HOLDLOCK)
            ON l.container_level_id=p.container_level_id
        WHERE l.container_id=@container;
        IF @levels IS NULL OR @levels=0 OR @required IS NULL
            THROW 52638, 'Pallet levels are missing.', 1;

        IF @action='REOPEN_PARTIAL'
        BEGIN
            IF @status<>'PARTIAL'
               OR NOT EXISTS(SELECT 1 FROM dbo.ssi_PaS_Containers
                             WHERE container_id=@container AND closed_at IS NOT NULL
                               AND closed_by_user_id IS NOT NULL)
               OR @actual<=0 OR @actual>=@required
               OR NOT EXISTS(SELECT 1 FROM dbo.ssi_PaS_PartialClosures
                             WHERE container_id=@container
                               AND actual_pieces=@actual AND required_pieces=@required)
               OR NOT EXISTS(SELECT 1 FROM dbo.ssi_PaS_PackingAudit
                             WHERE container_id=@container AND event_type='CLOSE_PARTIAL')
                THROW 52639, 'Pallet partial close and piece counts do not match.', 1;
            IF EXISTS(
                SELECT 1 FROM dbo.ssi_PaS_ContainerLevels l
                CROSS APPLY(SELECT COUNT(*) AS packed FROM dbo.ssi_PaS_ContainerPieces p
                            WHERE p.container_level_id=l.container_level_id) x
                WHERE l.container_id=@container AND (
                    x.packed>l.required_pieces OR
                    (l.status='CLOSED' AND x.packed<>l.required_pieces) OR
                    l.status NOT IN('OPEN','CLOSED')
                )
            ) THROW 52640, 'Level status or quantities are inconsistent.', 1;

            UPDATE dbo.ssi_PaS_Containers
            SET status='OPEN',closed_at=NULL,closed_by_user_id=NULL
            WHERE container_id=@container AND status='PARTIAL';
            IF @@ROWCOUNT<>1 THROW 52641, 'Could not reopen partial pallet.', 1;
            INSERT dbo.ssi_PaS_PackingAudit(event_type,container_id,actor_user_id,reason)
            VALUES('REOPEN_PARTIAL',@container,@authorizer,
                   LEFT(CONCAT(@reason, N' | ', @actual, N'/', @required, N' | ',@code),500));
        END
        ELSE IF @action='CORRECT_EMPTY_MODEL'
        BEGIN
            IF @status<>'CANCELLED' OR @actual<>0
               OR EXISTS(SELECT 1 FROM dbo.ssi_PaS_ScanRejections
                         WHERE container_id=@container)
               OR EXISTS(SELECT 1 FROM dbo.ssi_PaS_ScanRejectionEvents
                         WHERE container_id=@container)
               OR EXISTS(SELECT 1 FROM dbo.ssi_PaS_ContainerLevels
                         WHERE container_id=@container AND status<>'OPEN')
               OR EXISTS(SELECT 1 FROM dbo.ssi_PaS_PackingAudit
                         WHERE container_id=@container
                           AND (event_type NOT IN('OPEN_CONTAINER','CANCEL_CONTAINER')
                                OR product_id IS NOT NULL OR container_piece_id IS NOT NULL))
               OR EXISTS(SELECT 1 FROM dbo.ssi_PaS_PartialClosures WHERE container_id=@container)
                THROW 52642, 'Only cancelled, empty pallets without packing activity can change model.', 1;
            IF @target IS NULL OR @target=@currentPart
                THROW 52643, 'A different target model is required.', 1;
            SELECT @newConfig=cfg.configuration_id, @newTotal=cfg.total_pieces,
                   @newBU=pn.bu_id, @newNumber=pn.ssiPN
            FROM dbo.ssi_PaS_PalletConfigurations cfg WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.ssi_PartNumbers pn ON pn.pn_id=cfg.pn_id
            WHERE cfg.pn_id=@target AND cfg.is_active=1;
            IF @newConfig IS NULL OR @newBU<>@currentBU
                THROW 52644, 'Target model must have active configuration in the same BU.', 1;
            IF NOT EXISTS(SELECT 1 FROM dbo.quality_pn_scan_rules
                          WHERE pn_id=@target AND is_active=1 AND scan_count IN(1,2))
                THROW 52645, 'Target model has no compatible active scan rule.', 1;
            SELECT @levels=COUNT(*), @required=SUM(required_pieces)
            FROM dbo.ssi_PaS_PalletLevels WHERE configuration_id=@newConfig;
            IF @levels<=0 OR @required<>@newTotal OR
               (SELECT MAX(level_number) FROM dbo.ssi_PaS_PalletLevels
                WHERE configuration_id=@newConfig)<>@levels OR
               (SELECT MIN(level_number) FROM dbo.ssi_PaS_PalletLevels
                WHERE configuration_id=@newConfig)<>1
                THROW 52646, 'Target pallet level configuration is inconsistent.', 1;
            DELETE FROM dbo.ssi_PaS_ContainerLevels WHERE container_id=@container;
            UPDATE dbo.ssi_PaS_Containers
            SET configuration_id=@newConfig, status='OPEN',
                closed_at=NULL, closed_by_user_id=NULL
            WHERE container_id=@container AND status='CANCELLED';
            IF @@ROWCOUNT<>1 THROW 52647, 'Could not update pallet model.', 1;
            INSERT dbo.ssi_PaS_ContainerLevels(container_id,level_number,required_pieces)
            SELECT @container,level_number,required_pieces
            FROM dbo.ssi_PaS_PalletLevels WHERE configuration_id=@newConfig;
            IF @@ROWCOUNT<>@levels THROW 52648, 'Could not recreate levels.', 1;
            INSERT dbo.ssi_PaS_PackingAudit(event_type,container_id,actor_user_id,reason)
            VALUES('CORRECT_EMPTY_MODEL',@container,@authorizer,
                   LEFT(CONCAT(@reason,N' | ',@oldNumber,N' -> ',@newNumber),500));
        END;

        UPDATE dbo.ssi_PaS_PalletActionRequests
        SET status='COMPLETED',completed_at=SYSUTCDATETIME()
        WHERE request_id=@request_id AND status='PENDING';
        IF @@ROWCOUNT<>1 THROW 52649, 'Request completion conflict.', 1;

        COMMIT TRANSACTION;
        SELECT @container AS container_id,@code AS container_code,@action AS action_type,
               'COMPLETED' AS status;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT>0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH
END;
GO

IF DATABASE_PRINCIPAL_ID(N'ssi_PaS_RuntimeRole') IS NOT NULL
BEGIN
    GRANT EXECUTE ON OBJECT::dbo.ssi_PaS_BeginRecoveryAction TO ssi_PaS_RuntimeRole;
    GRANT EXECUTE ON OBJECT::dbo.ssi_PaS_CompleteRecoveryAction TO ssi_PaS_RuntimeRole;
END;
GO

SELECT name,modify_date FROM sys.procedures
WHERE name IN (N'ssi_PaS_BeginRecoveryAction', N'ssi_PaS_CompleteRecoveryAction');
