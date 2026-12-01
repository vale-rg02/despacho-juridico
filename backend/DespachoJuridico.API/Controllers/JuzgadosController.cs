using DespachoJuridico.API.Data;
using DespachoJuridico.API.DTOs;
using DespachoJuridico.API.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DespachoJuridico.API.Controllers;

// DJ-87: catálogo de Juzgado, dependiente de Sede.
[ApiController]
[Route("api/juzgados")]
[Authorize]
public class JuzgadosController : ControllerBase
{
    private readonly AppDbContext _context;

    public JuzgadosController(AppDbContext context)
    {
        _context = context;
    }

    // GET /api/juzgados?sedeId=3&materia=Civil&tipoJuicio=Oral%20Mercantil —
    // filtrado por Sede (y, opcionalmente, Materia -- DJ-122 -- y TipoJuicio)
    // para el combobox dependiente del formulario de expediente. Sin sedeId,
    // lista vacía (igual que EtapasCatalogoController.GetAll sin tipoJuicio)
    // -- no tiene sentido mostrar los 83 juzgados de todo el estado mezclados.
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] int? sedeId, [FromQuery] string? materia, [FromQuery] string? tipoJuicio = null)
    {
        if (sedeId == null)
            return Ok(new List<JuzgadoCatalogoResponse>());

        var juzgados = await _context.JuzgadosCatalogo
            .Include(j => j.Sede)
            .Where(j => j.SedeId == sedeId)
            .OrderBy(j => j.Nombre)
            .ToListAsync();

        var filtrados = string.IsNullOrWhiteSpace(materia)
            ? juzgados
            : juzgados.Where(j => j.EsMixto || (j.Materias != null && j.Materias.Contains(materia))).ToList();

        // Dentro de Mercantil, "Oral Mercantil" tiene juzgado propio, distinto
        // del Mercantil tradicional (mismo ramo y numeración de expediente
        // independiente -- ver el comentario de JuzgadoCoincide en
        // ScraperAcuerdosService.cs). ClasificarJuzgado no distingue los dos
        // en Materias (los junta en "Mercantil" a propósito, para no dejar el
        // combobox vacío si falta TipoJuicio), así que esta segunda pasada
        // afina con el mismo criterio por nombre ("Oral") una vez que ya se
        // conoce el TipoJuicio elegido -- antes de esto, ambos aparecían
        // juntos y un litigante podía elegir el que no correspondía (caso
        // real: expediente 571/2023, Oral Mercantil capturado sin "Oral").
        if (materia == "Mercantil" && !string.IsNullOrWhiteSpace(tipoJuicio))
        {
            bool EsOral(JuzgadoCatalogo j) => j.Nombre.Contains("Oral", StringComparison.OrdinalIgnoreCase);
            if (tipoJuicio == "Oral Mercantil")
                filtrados = filtrados.Where(j => j.EsMixto || EsOral(j)).ToList();
            else if (tipoJuicio == "Ordinario Mercantil" || tipoJuicio == "Especial Mercantil")
                filtrados = filtrados.Where(j => j.EsMixto || !EsOral(j)).ToList();
        }

        // DJ-122: en varias sedes el catálogo no tiene ningún juzgado con la
        // Materia (o, ahora, el TipoJuicio) confirmado ni un Mixto que la
        // cubra (dato incompleto/ambiguo, ver ClasificarJuzgado en
        // DbSeeder) -- en vez de dejar el combobox vacío y bloquear la
        // captura, se regresa la sede completa sin filtrar, igual que antes
        // de que este filtro existiera.
        var resultado = filtrados.Count > 0 ? filtrados : juzgados;

        return Ok(resultado.Select(j => new JuzgadoCatalogoResponse
        {
            Id = j.Id,
            Nombre = j.Nombre,
            SedeId = j.SedeId,
            SedeNombre = j.Sede.Nombre
        }));
    }

    // POST /api/juzgados — solo admin (mismo criterio que SedesController).
    [HttpPost]
    [Authorize(Policy = "AccesoAdmin")]
    public async Task<IActionResult> Create([FromBody] CrearJuzgadoRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var sede = await _context.SedesCatalogo.FindAsync(request.SedeId);
        if (sede == null)
            return BadRequest(new { mensaje = "La sede indicada no existe" });

        var nombre = request.Nombre.Trim();
        if (await _context.JuzgadosCatalogo.AnyAsync(j => j.SedeId == request.SedeId && j.Nombre == nombre))
            return BadRequest(new { mensaje = "Ya existe un juzgado con ese nombre en esa sede" });

        var juzgado = new JuzgadoCatalogo { Nombre = nombre, SedeId = request.SedeId };
        _context.JuzgadosCatalogo.Add(juzgado);
        await _context.SaveChangesAsync();

        return CreatedAtAction(nameof(GetAll), new { sedeId = juzgado.SedeId }, new JuzgadoCatalogoResponse
        {
            Id = juzgado.Id,
            Nombre = juzgado.Nombre,
            SedeId = juzgado.SedeId,
            SedeNombre = sede.Nombre
        });
    }
}
