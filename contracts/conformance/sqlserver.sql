-- The table of the client conformance scenario (SQL Server). See ../README.md.
if object_id('dbo.sda_conformance', 'U') is not null drop table dbo.sda_conformance
GO
create table dbo.sda_conformance (
    id          int            not null primary key,
    name        nvarchar(100)  not null,
    country     nvarchar(50)   null,
    amount      decimal(18, 2) null,
    created_on  datetime2(0)   null,
    is_active   bit            null
)
