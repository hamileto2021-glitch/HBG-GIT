using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSM.Infrastructure.PostgreSqlMigrations.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionPaymentPlanSelection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BillingCycle",
                table: "SubscriptionPayments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateOnly>(
                name: "PaymentDate",
                table: "SubscriptionPayments",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<string>(
                name: "PlanCodeSnapshot",
                table: "SubscriptionPayments",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PlanNameSnapshot",
                table: "SubscriptionPayments",
                type: "character varying(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProofSha256",
                table: "SubscriptionPayments",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SubscriptionPlanId",
                table: "SubscriptionPayments",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql("""
                UPDATE "SubscriptionPayments" AS payment
                SET
                    "PaymentDate" = (payment."SubmittedAtUtc" AT TIME ZONE 'UTC')::date,
                    "BillingCycle" = subscription."BillingCycle",
                    "SubscriptionPlanId" = subscription."SubscriptionPlanId",
                    "PlanCodeSnapshot" = plan."Code",
                    "PlanNameSnapshot" = plan."Name"
                FROM "CompanySubscriptions" AS subscription
                INNER JOIN "SubscriptionPlans" AS plan
                    ON plan."Id" = subscription."SubscriptionPlanId"
                WHERE payment."CompanySubscriptionId" = subscription."Id";

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM "SubscriptionPayments"
                        WHERE "SubscriptionPlanId" = '00000000-0000-0000-0000-000000000000'::uuid
                           OR "BillingCycle" = ''
                           OR "PlanCodeSnapshot" = ''
                           OR "PlanNameSnapshot" = ''
                           OR "PaymentDate" = DATE '0001-01-01'
                           OR "PaymentDate" = '-infinity'::date
                    ) THEN
                        RAISE EXCEPTION
                            'Subscription payment backfill incomplete; refusing to add constraints.';
                    END IF;
                END $$;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionPayments_SubscriptionPlanId",
                table: "SubscriptionPayments",
                column: "SubscriptionPlanId");

            migrationBuilder.AddForeignKey(
                name: "FK_SubscriptionPayments_SubscriptionPlans_SubscriptionPlanId",
                table: "SubscriptionPayments",
                column: "SubscriptionPlanId",
                principalTable: "SubscriptionPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SubscriptionPayments_SubscriptionPlans_SubscriptionPlanId",
                table: "SubscriptionPayments");

            migrationBuilder.DropIndex(
                name: "IX_SubscriptionPayments_SubscriptionPlanId",
                table: "SubscriptionPayments");

            migrationBuilder.DropColumn(
                name: "BillingCycle",
                table: "SubscriptionPayments");

            migrationBuilder.DropColumn(
                name: "PaymentDate",
                table: "SubscriptionPayments");

            migrationBuilder.DropColumn(
                name: "PlanCodeSnapshot",
                table: "SubscriptionPayments");

            migrationBuilder.DropColumn(
                name: "ProofSha256",
                table: "SubscriptionPayments");

            migrationBuilder.DropColumn(
                name: "PlanNameSnapshot",
                table: "SubscriptionPayments");

            migrationBuilder.DropColumn(
                name: "SubscriptionPlanId",
                table: "SubscriptionPayments");
        }
    }
}
