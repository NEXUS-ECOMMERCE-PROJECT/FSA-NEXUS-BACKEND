namespace Notification.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Notification.Domain.Entities;
public sealed class AuctionSellerResultDispatchConfiguration : IEntityTypeConfiguration<AuctionSellerResultDispatch>
{
    public void Configure(EntityTypeBuilder<AuctionSellerResultDispatch> b)
    {
        b.HasKey(x => x.Id); b.HasQueryFilter(x => !x.IsDeleted); b.Property(x => x.RequestHash).HasMaxLength(64).IsRequired();
        b.HasIndex(x => x.AuctionId); b.HasIndex(x => x.ResultId); b.HasIndex(x => x.WinningBidId); b.HasIndex(x => x.OrderId); b.HasIndex(x => x.NotificationId).IsUnique();
        b.HasOne<NotificationRecord>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Restrict);
    }
}
