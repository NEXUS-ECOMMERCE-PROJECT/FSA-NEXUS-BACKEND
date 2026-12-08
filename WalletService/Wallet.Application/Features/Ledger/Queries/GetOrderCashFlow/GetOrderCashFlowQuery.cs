namespace Wallet.Application.Features.Ledger.Queries.GetOrderCashFlow;

using System;
using System.ComponentModel.DataAnnotations;
using MediatR;

public sealed record GetOrderCashFlowQuery(
    DateTimeOffset FromDate,
    DateTimeOffset ToDate,
    string Bucket = "month",
    [Range(1, int.MaxValue)] int Page = 1,
    [Range(1, 100)] int PageSize = 20) : IRequest<OrderCashFlowResult>;
