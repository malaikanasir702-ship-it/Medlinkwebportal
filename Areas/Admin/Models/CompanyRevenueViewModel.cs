using System;
using System.Collections.Generic;

namespace MedLinkPortal.Areas.Admin.Models
{
    public class CompanyRevenueViewModel
    {
        public string Period { get; set; } = "all"; // all, weekly, monthly, yearly, custom
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public string SelectedChannel { get; set; } = "all";

        public decimal TotalCompanyRevenue { get; set; }
        public decimal TotalGrossVolume { get; set; }
        public decimal TotalPartnerPayouts { get; set; }
        public decimal EffectiveTakeRatePercent { get; set; }
        public decimal AverageEarningPerTx { get; set; }
        public int TotalTransactions { get; set; }

        // Dynamic configured rates (for UI labels)
        public decimal ConsultRatePercent { get; set; }
        public decimal TriageRatePercent { get; set; }
        public decimal LabRatePercent { get; set; }
        public decimal PharmacyRatePercent { get; set; }
        public decimal TourismRatePercent { get; set; }
        public decimal WithdrawalRatePercent { get; set; }

        // Channel breakdown
        public decimal ConsultationFeeRevenue { get; set; }
        public decimal ConsultationGrossVolume { get; set; }
        public int ConsultationCount { get; set; }

        public decimal TriageRevenue { get; set; }
        public decimal TriageGrossVolume { get; set; }
        public int TriageCount { get; set; }

        public decimal SubscriptionRevenue { get; set; }
        public int SubscriptionCount { get; set; }

        public decimal AiSubscriptionRevenue { get; set; }
        public int AiSubscriptionCount { get; set; }

        public decimal LabCommissionRevenue { get; set; }
        public decimal LabGrossVolume { get; set; }
        public int LabCount { get; set; }

        public decimal PharmacyCommissionRevenue { get; set; }
        public decimal PharmacyGrossVolume { get; set; }
        public int PharmacyCount { get; set; }

        public decimal TourismCommissionRevenue { get; set; }
        public decimal TourismGrossVolume { get; set; }
        public int TourismCount { get; set; }

        public decimal WithdrawalFeeRevenue { get; set; }
        public decimal WithdrawalGrossVolume { get; set; }
        public int WithdrawalCount { get; set; }

        public decimal OtherBillingRevenue { get; set; }
        public int OtherBillingCount { get; set; }

        // Pipeline / Pending Revenue (Unsettled / Awaiting Payment)
        public decimal PendingTourismGross { get; set; }
        public int PendingTourismCount { get; set; }
        public decimal PendingWithdrawalGross { get; set; }
        public int PendingWithdrawalCount { get; set; }
        public decimal PendingLabGross { get; set; }
        public int PendingLabCount { get; set; }
        public decimal PendingPharmacyGross { get; set; }
        public int PendingPharmacyCount { get; set; }

        // Trend chart series
        public List<string> TrendLabels { get; set; } = new();
        public List<decimal> TrendValues { get; set; } = new();

        // Channel breakdown table & doughnut
        public List<ChannelSummaryItem> ChannelBreakdown { get; set; } = new();

        // Top revenue generating parties (Doctors, Labs, Patients/Hospitals)
        public List<TopPartyRevenueItem> TopParties { get; set; } = new();

        public List<RevenueLedgerItem> Ledger { get; set; } = new();
    }

    public class ChannelSummaryItem
    {
        public string Channel { get; set; } = string.Empty;
        public string ChannelKey { get; set; } = string.Empty;
        public string RateLabel { get; set; } = string.Empty;
        public int Count { get; set; }
        public decimal GrossVolume { get; set; }
        public decimal CompanyRevenue { get; set; }
        public decimal PartnerPayout { get; set; }
        public decimal SharePercent { get; set; }
    }

    public class TopPartyRevenueItem
    {
        public string Party { get; set; } = string.Empty;
        public string PrimaryChannel { get; set; } = string.Empty;
        public int Transactions { get; set; }
        public decimal GrossVolume { get; set; }
        public decimal CompanyRevenue { get; set; }
    }

    public class RevenueLedgerItem
    {
        public DateTime Date { get; set; }
        public string Channel { get; set; } = string.Empty;
        public string ChannelKey { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public string Party { get; set; } = string.Empty;
        public decimal GrossAmount { get; set; }
        public string CommissionRate { get; set; } = string.Empty;
        public decimal CompanyEarning { get; set; }
        public decimal PartnerPayout => Math.Max(0m, GrossAmount - CompanyEarning);
        public string Status { get; set; } = "Completed";
    }
}
