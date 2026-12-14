-- The table of the client conformance scenario (PostgreSQL). See ../README.md.
drop table if exists public.sda_conformance;
create table public.sda_conformance (
    id          integer        not null primary key,
    name        varchar(100)   not null,
    country     varchar(50)    null,
    amount      numeric(18, 2) null,
    created_on  timestamp(0)   null,
    is_active   boolean        null
);
