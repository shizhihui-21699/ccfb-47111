using Pawnshop.Domain.Pricing;
using Pawnshop.Domain.Sales;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Application.Results;

public sealed record CreateTicketResult(PawnTicket Ticket, IReadOnlyList<ValuationSnapshot> Valuations);

public sealed record RenewalResult(PawnTicket Ticket, FeeBreakdown Settlement, PaymentRecord Payment, decimal Change);

public sealed record RedemptionResult(PawnTicket Ticket, FeeBreakdown Settlement, PaymentRecord Payment, decimal Change);

public sealed record PartialRedemptionResult(
    PawnTicket OldTicket,
    PawnTicket NewTicket,
    FeeBreakdown Settlement,
    PaymentRecord Payment,
    IReadOnlyList<PawnItem> RedeemedItems,
    decimal RedeemedPrincipal,
    decimal TotalDue,
    decimal Change,
    IReadOnlyList<ValuationSnapshot> Revaluations);

public sealed record DeadPledgeSweepResult(IReadOnlyList<PawnTicket> DeadPledgedTickets, DateOnly AsOf);

public sealed record DeadPledgeResult(PawnTicket Ticket);

public sealed record DisposalResult(PawnTicket Ticket, DeadPledgeDisposal Disposal, ProceedsWaterfall Waterfall);

public sealed record SurplusRefundResult(PawnTicket Ticket, CustomerSurplusRefund Refund);
