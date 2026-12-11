using Gateway.Api.Admin.Dtos;
using Gateway.Application.Admin.Specifications;
using Gateway.Domain.ProxyConfig;
using Gateway.Infrastructure.Database.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Gateway.Api.Controllers.Admin;

[ApiController]
[Route("admin/proxy-config")]
[Authorize(Policy = "AdminOnly")]
public sealed class ProxyConfigAdminController : ControllerBase {
    private readonly IUnitOfWork _uow;

    public ProxyConfigAdminController(IUnitOfWork uow) {
        _uow = uow;
    }

    [HttpGet("active")]
    public async Task<ActionResult<ProxyConfigRoot>> GetActive(CancellationToken ct) {
        var repo = _uow.Repository<ProxyConfigRoot>();
        var cfg = await repo.FirstOrDefaultAsync(new ActiveProxyConfigSpec(), ct);

        return cfg is null ? NotFound("No active proxy config found.") : Ok(cfg);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProxyConfigRoot>> GetById(Guid id, CancellationToken ct) {
        var repo = _uow.Repository<ProxyConfigRoot>();
        var cfg = await repo.FirstOrDefaultAsync(new ProxyConfigByIdSpec(id), ct);

        return cfg is null ? NotFound($"Proxy config '{id}' not found.") : Ok(cfg);
    }

    [HttpPost]
    public async Task<ActionResult> Create([FromBody] CreateProxyConfigRequest req, CancellationToken ct) {
        var repo = _uow.Repository<ProxyConfigRoot>();

        var newCfg = new ProxyConfigRoot(req.Version, req.IsActive);
        await repo.AddAsync(newCfg, ct);
        await _uow.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(GetById), new { id = newCfg.Id }, new { newCfg.Id, newCfg.Version, newCfg.IsActive });
    }

    [HttpPost("{id:guid}/deactivate")]
    public async Task<ActionResult> Deactivate(Guid id, CancellationToken ct) {
        var repo = _uow.Repository<ProxyConfigRoot>();
        var cfg = await repo.GetByIdAsync(id, ct);
        if (cfg is null) return NotFound($"Proxy config '{id}' not found.");

        cfg.Deactivate();
        await _uow.SaveChangesAsync(ct);

        return Ok(new { Message = "Proxy config deactivated.", cfg.Id, cfg.IsActive });
    }

    /// <summary>
    /// Activa una config y desactiva cualquier otra activa. La config activada recibe una
    /// versión mayor que todas las existentes, porque el proveedor de YARP detecta los cambios
    /// comparando solo la versión.
    /// </summary>
    [HttpPost("{id:guid}/set-active")]
    public async Task<ActionResult> SetActive(Guid id, CancellationToken ct) {
        var repo = _uow.Repository<ProxyConfigRoot>();

        var target = await repo.GetByIdAsync(id, ct);
        if (target is null) return NotFound($"Proxy config '{id}' not found.");

        var current = await repo.FirstOrDefaultAsync(new ActiveProxyConfigSpec(), ct);
        if (current is not null && current.Id == target.Id)
            return Ok(new { Message = "Proxy config is already active.", ActiveId = target.Id, target.Version });

        var all = await repo.ListAsync(ct);
        foreach (var cfg in all.Where(c => c.IsActive && c.Id != target.Id))
            cfg.Deactivate();

        target.ActivateAsVersion(all.Max(c => c.Version) + 1);

        await _uow.SaveChangesAsync(ct);
        return Ok(new { Message = "Active proxy config switched.", ActiveId = target.Id, target.Version });
    }
}
