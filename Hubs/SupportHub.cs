using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MedLinkPortal.Hubs
{
    [Authorize]
    public class SupportHub : Hub
    {
        public async Task JoinSupportAdmins()
        {
            if (Context.User?.IsInRole("Admin") == true)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, "SupportAdmins");
            }
        }

        public async Task JoinSupportAgent(string agentId)
        {
            if (Context.User?.IsInRole("SupportAgent") == true || Context.User?.IsInRole("Admin") == true)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, "SupportAgents");
                if (!string.IsNullOrWhiteSpace(agentId))
                {
                    await Groups.AddToGroupAsync(Context.ConnectionId, $"Agent_{agentId}");
                }
            }
        }

        public async Task JoinTicketRoom(int ticketId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"Ticket_{ticketId}");
        }

        public async Task LeaveTicketRoom(int ticketId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"Ticket_{ticketId}");
        }
    }
}

