-- 038_assistant.sql
-- The assistant (docs/design/assistant.md, Phase 1): conversations, their messages and tool calls, pending actions, the alias
-- vault, the usage log and the last gate's incidents. Conversations are not business records: the application writes these
-- tables through its own AssistantDbContext, so nothing reaches the hash-chained audit log, and they have no foreign keys to
-- business or Identity tables (remove-test-set and the retention job are unaffected). Messages and tool calls are stored with
-- aliases only; the vault stores alias -> entity key and field, never the value. No message text in AssistantUsage.
-- The application starts without these tables while Features:Assistant is off (the default).
-- Additive and idempotent; a second run changes nothing. Safe on a new installation (db/install) and on an updated database.
-- SQL Server 2019 (level 150). Run with sqlcmd -I.

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

IF OBJECT_ID(N'dbo.AssistantConversations', N'U') IS NULL
CREATE TABLE dbo.AssistantConversations
(
    ConversationId uniqueidentifier NOT NULL CONSTRAINT PK_AssistantConversations PRIMARY KEY,
    UserId         nvarchar(450)    NOT NULL,
    MembershipId   int              NOT NULL,
    OrgId          int              NOT NULL,
    Language       varchar(10)      NOT NULL,
    CreatedAt      datetime2        NOT NULL,
    LastMessageAt  datetime2        NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AssistantConversations_User' AND object_id = OBJECT_ID(N'dbo.AssistantConversations'))
    CREATE INDEX IX_AssistantConversations_User ON dbo.AssistantConversations (UserId, LastMessageAt);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AssistantConversations_LastMessageAt' AND object_id = OBJECT_ID(N'dbo.AssistantConversations'))
    CREATE INDEX IX_AssistantConversations_LastMessageAt ON dbo.AssistantConversations (LastMessageAt);
GO

-- one row per message as sent to the model: role user (text or tool results) or assistant (text, tool calls, provider blocks)
IF OBJECT_ID(N'dbo.AssistantMessages', N'U') IS NULL
CREATE TABLE dbo.AssistantMessages
(
    MessageId      bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AssistantMessages PRIMARY KEY,
    ConversationId uniqueidentifier NOT NULL
        CONSTRAINT FK_AssistantMessages_Conversation REFERENCES dbo.AssistantConversations (ConversationId) ON DELETE CASCADE,
    Seq            int              NOT NULL,
    Role           varchar(16)      NOT NULL CONSTRAINT CK_AssistantMessages_Role CHECK (Role IN ('user', 'assistant')),
    Kind           varchar(16)      NOT NULL CONSTRAINT CK_AssistantMessages_Kind CHECK (Kind IN ('text', 'tools', 'results')),
    Content        nvarchar(max)    NOT NULL,
    Provider       varchar(40)      NULL,
    CreatedAt      datetime2        NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AssistantMessages_Seq' AND object_id = OBJECT_ID(N'dbo.AssistantMessages'))
    CREATE UNIQUE INDEX UX_AssistantMessages_Seq ON dbo.AssistantMessages (ConversationId, Seq);
GO

IF OBJECT_ID(N'dbo.AssistantToolCalls', N'U') IS NULL
CREATE TABLE dbo.AssistantToolCalls
(
    ToolCallId     bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AssistantToolCalls PRIMARY KEY,
    ConversationId uniqueidentifier NOT NULL
        CONSTRAINT FK_AssistantToolCalls_Conversation REFERENCES dbo.AssistantConversations (ConversationId) ON DELETE CASCADE,
    Name           varchar(64)      NOT NULL,
    Arguments      nvarchar(4000)   NULL,
    Outcome        varchar(20)      NOT NULL,
    DurationMs     int              NOT NULL,
    CreatedAt      datetime2        NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AssistantToolCalls_Conversation' AND object_id = OBJECT_ID(N'dbo.AssistantToolCalls'))
    CREATE INDEX IX_AssistantToolCalls_Conversation ON dbo.AssistantToolCalls (ConversationId);
GO

-- a prepared action; the change happens only when the user confirms the card (Phase 1b). The id is an unguessable token.
IF OBJECT_ID(N'dbo.AssistantPendingActions', N'U') IS NULL
CREATE TABLE dbo.AssistantPendingActions
(
    ActionId       varchar(64)      NOT NULL CONSTRAINT PK_AssistantPendingActions PRIMARY KEY,
    ConversationId uniqueidentifier NOT NULL
        CONSTRAINT FK_AssistantPendingActions_Conversation REFERENCES dbo.AssistantConversations (ConversationId) ON DELETE CASCADE,
    UserId         nvarchar(450)    NOT NULL,
    MembershipId   int              NOT NULL,
    OrgId          int              NOT NULL,
    Kind           varchar(40)      NOT NULL,
    Payload        nvarchar(max)    NOT NULL,
    PayloadHash    char(64)         NOT NULL,
    State          varchar(16)      NOT NULL
        CONSTRAINT CK_AssistantPendingActions_State CHECK (State IN ('Pending', 'Executing', 'Confirmed', 'Cancelled', 'Expired', 'Failed')),
    CreatedAt      datetime2        NOT NULL,
    ExpiresAt      datetime2        NOT NULL,
    DecidedAt      datetime2        NULL,
    Result         nvarchar(2000)   NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AssistantPendingActions_Conversation' AND object_id = OBJECT_ID(N'dbo.AssistantPendingActions'))
    CREATE INDEX IX_AssistantPendingActions_Conversation ON dbo.AssistantPendingActions (ConversationId, State);
GO

-- the alias vault: alias -> entity key and field (no value). Kind P person, T phone, E e-mail, N number of a person, L link.
IF OBJECT_ID(N'dbo.AssistantAliases', N'U') IS NULL
CREATE TABLE dbo.AssistantAliases
(
    ConversationId uniqueidentifier NOT NULL
        CONSTRAINT FK_AssistantAliases_Conversation REFERENCES dbo.AssistantConversations (ConversationId) ON DELETE CASCADE,
    Alias          nvarchar(16)     NOT NULL,
    Kind           char(1)          NOT NULL CONSTRAINT CK_AssistantAliases_Kind CHECK (Kind IN ('P', 'T', 'E', 'N', 'L')),
    EntityType     varchar(40)      NOT NULL,
    EntityKey      nvarchar(450)    NOT NULL,
    Field          varchar(40)      NOT NULL,
    CreatedAt      datetime2        NOT NULL,
    CONSTRAINT PK_AssistantAliases PRIMARY KEY (ConversationId, Alias)
);
GO

-- per turn: provider, model, tokens, duration, tools (name, duration, outcome); never message text
IF OBJECT_ID(N'dbo.AssistantUsage', N'U') IS NULL
CREATE TABLE dbo.AssistantUsage
(
    UsageId        bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AssistantUsage PRIMARY KEY,
    At             datetime2        NOT NULL,
    UserId         nvarchar(450)    NOT NULL,
    OrgId          int              NOT NULL,
    ConversationId uniqueidentifier NULL,
    Provider       varchar(40)      NOT NULL,
    Model          varchar(100)     NULL,
    InputTokens    int              NOT NULL,
    OutputTokens   int              NOT NULL,
    DurationMs     int              NOT NULL,
    Rounds         int              NOT NULL,
    Outcome        varchar(30)      NOT NULL,
    Tools          nvarchar(2000)   NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AssistantUsage_OrgAt' AND object_id = OBJECT_ID(N'dbo.AssistantUsage'))
    CREATE INDEX IX_AssistantUsage_OrgAt ON dbo.AssistantUsage (OrgId, At) INCLUDE (InputTokens, OutputTokens);
GO

-- the last gate's blocks: which kinds of value, how many; never the value
IF OBJECT_ID(N'dbo.AssistantIncidents', N'U') IS NULL
CREATE TABLE dbo.AssistantIncidents
(
    IncidentId     bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AssistantIncidents PRIMARY KEY,
    At             datetime2        NOT NULL,
    UserId         nvarchar(450)    NOT NULL,
    OrgId          int              NOT NULL,
    ConversationId uniqueidentifier NULL,
    Kind           varchar(30)      NOT NULL,
    Detail         nvarchar(400)    NULL
);
GO
