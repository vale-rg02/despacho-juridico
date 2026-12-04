using DespachoJuridico.API.Models;
using Microsoft.EntityFrameworkCore;

namespace DespachoJuridico.API.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    // Mapea la función unaccent() de Postgres (extensión "unaccent") — permite que
    // una búsqueda por "Mexico" encuentre "México" y viceversa. Solo se puede usar
    // dentro de una expresión LINQ traducida por EF Core (ver
    // ExpedientesController.AplicarFiltroBusqueda); llamarla fuera de una consulta
    // lanza NotSupportedException a propósito.
    [DbFunction("unaccent", IsBuiltIn = true)]
    public static string Unaccent(string texto) => throw new NotSupportedException();

    public DbSet<Usuario> Usuarios => Set<Usuario>();
    public DbSet<Banco> Bancos => Set<Banco>();
    public DbSet<Expediente> Expedientes => Set<Expediente>();
    public DbSet<EtapaCatalogo> EtapasCatalogo => Set<EtapaCatalogo>();
    public DbSet<HistorialEtapa> HistorialEtapas => Set<HistorialEtapa>();
    public DbSet<Notificacion> Notificaciones => Set<Notificacion>();
    public DbSet<BitacoraCambio> BitacoraCambios => Set<BitacoraCambio>();
    public DbSet<AcuerdoScrapeado> AcuerdosScrapeados { get; set; }
    public DbSet<Cita> Citas => Set<Cita>();
    public DbSet<ExpedienteAcceso> ExpedienteAccesos => Set<ExpedienteAcceso>();
    public DbSet<SedeCatalogo> SedesCatalogo => Set<SedeCatalogo>();
    public DbSet<JuzgadoCatalogo> JuzgadosCatalogo => Set<JuzgadoCatalogo>();
    public DbSet<EstadoScraper> EstadosScraper => Set<EstadoScraper>();
    public DbSet<NotaEtapa> NotasEtapa => Set<NotaEtapa>();
    public DbSet<AcuerdoVistoPorUsuario> AcuerdoVistoPorUsuarios => Set<AcuerdoVistoPorUsuario>();
    public DbSet<BitacoraEvaluacionScraper> BitacoraEvaluacionScraper => Set<BitacoraEvaluacionScraper>();
    public DbSet<BitacoraDescarteItemizado> BitacoraDescarteItemizado => Set<BitacoraDescarteItemizado>();
    public DbSet<HallazgoAuditoria> HallazgosAuditoria => Set<HallazgoAuditoria>();
    public DbSet<RevisionCandidatoFraseGenerica> RevisionesCandidatoFraseGenerica => Set<RevisionCandidatoFraseGenerica>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Expediente tiene dos FKs a Usuario � hay que decirle a EF cu�l es cu�l
        modelBuilder.Entity<Expediente>()
            .HasOne(e => e.UsuarioAsignado)
            .WithMany(u => u.ExpedientesAsignados)
            .HasForeignKey(e => e.UsuarioAsignadoId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Expediente>()
            .HasOne(e => e.CreadoPor)
            .WithMany(u => u.ExpedientesCreados)
            .HasForeignKey(e => e.CreadoPorId)
            .OnDelete(DeleteBehavior.Restrict);

        // Autoreferencia (expediente relacionado)
        modelBuilder.Entity<Expediente>()
            .HasOne(e => e.ExpedienteRelacionado)
            .WithMany()
            .HasForeignKey(e => e.ExpedienteRelacionadoId)
            .OnDelete(DeleteBehavior.SetNull);

        // Enums guardados como string en la BD (m�s legible que n�meros)
        modelBuilder.Entity<Expediente>()
            .Property(e => e.Estado)
            .HasConversion<string>();

        modelBuilder.Entity<Expediente>()
            .Property(e => e.Prioridad)
            .HasConversion<string>();

        modelBuilder.Entity<Usuario>()
            .Property(u => u.Rol)
            .HasConversion<string>();

        modelBuilder.Entity<Notificacion>()
            .Property(n => n.Canal)
            .HasConversion<string>();

        // Evita duplicados a nivel de BD si el cron y un trigger manual llegaran a solaparse.
        // Sobre SintesisHash (huella MD5 de Sintesis), no sobre Sintesis directo --
        // un índice btree sobre el texto completo revienta el INSERT cuando la
        // síntesis de ADISON es inusualmente larga (ver comentario en el modelo).
        modelBuilder.Entity<AcuerdoScrapeado>()
            .HasIndex(a => new { a.ExpedienteId, a.FechaAcuerdo, a.SintesisHash })
            .IsUnique();

        // DJ-106: sin esto, /no-vistos (polling cada 60s) y las colas del reporte
        // diario (Oculto+Confianza+FechaDetectado) hacían seq scan completo de la
        // tabla -- barato hoy (~5,200 filas), pero esta tabla no tiene retención y
        // crece sin tope. Un índice compuesto cubre ambos consumidores: /no-vistos
        // solo filtra por Oculto (prefijo izquierdo del índice), el reporte filtra
        // por los tres campos juntos.
        modelBuilder.Entity<AcuerdoScrapeado>()
            .HasIndex(a => new { a.Oculto, a.Confianza, a.FechaDetectado });

        // DJ-137: un candidato solo puede tener una revisión vigente -- evita el
        // estado de "aprobado y descartado a la vez" a nivel de BD, no solo en el
        // endpoint.
        modelBuilder.Entity<RevisionCandidatoFraseGenerica>()
            .HasIndex(r => r.CandidatoNormalizado)
            .IsUnique();

        // Si se elimina el expediente, la cita se conserva sin vincular (no se borra la cita)
        modelBuilder.Entity<Cita>()
            .HasOne(c => c.Expediente)
            .WithMany()
            .HasForeignKey(c => c.ExpedienteId)
            .OnDelete(DeleteBehavior.SetNull);

        // Sin esto quedaba en NO ACTION por default: no se podía eliminar una etapa
        // que ya hubiera generado notificaciones. Se conserva el historial de la
        // notificación, solo se desvincula de la etapa eliminada.
        modelBuilder.Entity<Notificacion>()
            .HasOne(n => n.HistorialEtapa)
            .WithMany(h => h.Notificaciones)
            .HasForeignKey(n => n.HistorialEtapaId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ExpedienteAcceso>()
            .HasOne(a => a.Expediente)
            .WithMany(e => e.Accesos)
            .HasForeignKey(a => a.ExpedienteId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ExpedienteAcceso>()
            .HasOne(a => a.Usuario)
            .WithMany()
            .HasForeignKey(a => a.UsuarioId)
            .OnDelete(DeleteBehavior.Cascade);

        // Evita agregar al mismo usuario dos veces como colaborador del mismo expediente
        modelBuilder.Entity<ExpedienteAcceso>()
            .HasIndex(a => new { a.ExpedienteId, a.UsuarioId })
            .IsUnique();

        modelBuilder.Entity<AcuerdoVistoPorUsuario>()
            .HasOne(v => v.Acuerdo)
            .WithMany(a => a.VistosPor)
            .HasForeignKey(v => v.AcuerdoId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<AcuerdoVistoPorUsuario>()
            .HasOne(v => v.Usuario)
            .WithMany()
            .HasForeignKey(v => v.UsuarioId)
            .OnDelete(DeleteBehavior.Cascade);

        // Un usuario solo puede haber "visto" un acuerdo una vez -- marcar visto
        // debe ser idempotente, nunca duplicar la fila
        modelBuilder.Entity<AcuerdoVistoPorUsuario>()
            .HasIndex(v => new { v.AcuerdoId, v.UsuarioId })
            .IsUnique();

        // Jerarquía de etapas para submenús (ej. Remate → Almonedas, DJ-76) —
        // Restrict en vez de Cascade: borrar un padre nunca debe arrastrar a sus
        // hijas en cascada, hay que desvincularlas explícitamente primero.
        modelBuilder.Entity<EtapaCatalogo>()
            .HasOne(e => e.EtapaPadre)
            .WithMany(e => e.Subetapas)
            .HasForeignKey(e => e.EtapaPadreId)
            .OnDelete(DeleteBehavior.Restrict);

        // DJ-112/DJ-87: catálogo de Sede/Juzgado. Restrict -- una Sede con
        // juzgados no se puede borrar sin antes desvincularlos (nunca se borra
        // ninguna de las dos desde la app hoy, pero evita un borrado accidental
        // en cascada si algún día se agrega esa opción).
        modelBuilder.Entity<JuzgadoCatalogo>()
            .HasOne(j => j.Sede)
            .WithMany(s => s.Juzgados)
            .HasForeignKey(j => j.SedeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<SedeCatalogo>()
            .HasIndex(s => s.Nombre)
            .IsUnique();

        // Único por Sede, no global -- dos municipios distintos sí pueden tener
        // un juzgado con el mismo nombre corto (ej. "Juzgado Mixto").
        modelBuilder.Entity<JuzgadoCatalogo>()
            .HasIndex(j => new { j.SedeId, j.Nombre })
            .IsUnique();

        // DJ-140: igual que CreadoPorId en Expediente -- Restrict, nunca se
        // borra un Usuario que ya haya registrado un hallazgo.
        modelBuilder.Entity<HallazgoAuditoria>()
            .HasOne(h => h.RegistradoPor)
            .WithMany()
            .HasForeignKey(h => h.RegistradoPorId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}