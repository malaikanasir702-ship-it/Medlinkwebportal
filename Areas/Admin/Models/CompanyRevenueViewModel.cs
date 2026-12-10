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
        public int TotalTransactions { get; set; }

        // Channel breakdown
        public decimal ConsultationFeeRevenue { get; set; }
        public int ConsultationCount { get; set; }

        public decimal TriageRevenue { get; set; }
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

        public decimal WithdrawalFeeRevenue { get; set; }
        public int WithdrawalCount { get; set; }

        public decimal OtherBillingRevenue { get; set; }
        public int OtherBillingCount { get; set; }

        // Trend chart series
        public List<string> TrendLabels { get; set; } = new();
        public List<decimal> TrendValues { get; set; } = new();

        public List<RevenueLedgerItem> Ledger { get; set; } = new();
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
        public string Status { get; set; } = "Completed";
    }
}

