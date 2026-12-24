using Audexa.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace Audexa.Backend.Controllers;

[ApiController]
[Route("api/audio-devices")]
public class AudioDevicesController : ControllerBase
{
    private readonly IAudioDeviceService _audioDeviceService;

    public AudioDevicesController(IAudioDeviceService audioDeviceService)
    {
        _audioDeviceService = audioDeviceService;
    }

    [HttpGet]
    public ActionResult<AudioDevicesResponse> Get()
    {
        return Ok(_audioDeviceService.GetDevices());
    }
}
