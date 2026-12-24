using Microsoft.AspNetCore.Mvc;

namespace Audexa.Backend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class HealthController : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new
        {
            status = "ok",
            service = "audexa-backend",
            timestamp = DateTime.UtcNow
        });
    }
}