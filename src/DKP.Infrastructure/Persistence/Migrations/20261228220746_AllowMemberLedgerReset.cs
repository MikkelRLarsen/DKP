using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DKP.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowMemberLedgerReset : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION reject_ledger_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' AND OLD."UserId"::text = current_setting('dkp.reset_user_id', true) THEN
                        RETURN OLD;
                    END IF;
                    RAISE EXCEPTION 'Ledger events are append-only';
                END;
                $$;

                -- Function-local scope restores the previous setting even on an exception.
                CREATE FUNCTION reset_member_ledger(member_id uuid) RETURNS void
                LANGUAGE plpgsql SET dkp.reset_user_id TO '' AS $$
                BEGIN
                    PERFORM set_config('dkp.reset_user_id', member_id::text, true);
                    DELETE FROM "DkpEvents" WHERE "UserId" = member_id;
                END;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION reset_member_ledger(uuid);
                CREATE OR REPLACE FUNCTION reject_ledger_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Ledger events are append-only';
                END;
                $$;
                """);
        }
    }
}
