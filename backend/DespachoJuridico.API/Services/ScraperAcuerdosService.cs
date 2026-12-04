using DespachoJuridico.API.Data;
using DespachoJuridico.API.DTOs;
using DespachoJuridico.API.Models;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;


namespace DespachoJuridico.API.Services;

public class ScraperAcuerdosService : BackgroundService
{
    private const int UmbralFallosConsecutivos = 3;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ScraperAcuerdosService> _logger;
    private readonly IConfiguration _config;
    private readonly HttpClient _httpClient;
    private readonly Dictionary<int, int> _fallosConsecutivosPorJuzgado = new();

    // DJ-102: evita que el ciclo automático y una corrida manual (botón "Actualizar
    // expedientes" del litigante) le peguen a ADISON al mismo tiempo -- una espera a
    // que la otra termine, nunca corren en paralelo.
    private readonly SemaphoreSlim _scrapingLock = new(1, 1);

    internal static readonly Dictionary<int, string> Juzgados = new()
    {
        // ── HERMOSILLO ─────────────────────────────────────────────────────
        { 152, "1ro Civil Hermosillo" },
        { 153, "2do Civil Hermosillo" },
        { 154, "3ro Civil Hermosillo" },
        { 158, "1ro Mercantil Hermosillo" },
        { 159, "2do Mercantil Hermosillo" },
        { 160, "3ro Mercantil Hermosillo" },
        { 161, "4to Mercantil Hermosillo" },
        // Oral Mercantil es un ramo y juzgado distintos al Mercantil tradicional
        // (IdUnidad propio en ADISON, numeración de expedientes independiente) —
        // no agregar sin también validar JuzgadoCoincide, ver nota ahí abajo.
        { 173, "1ro Oral Mercantil Hermosillo" },
        { 300, "2do Oral Mercantil Hermosillo" },
        { 174, "Arrendamiento Hermosillo" },
        { 155, "1ro Familiar Hermosillo" },
        { 156, "2do Familiar Hermosillo" },
        { 157, "3ro Familiar Hermosillo" },
        { 296, "4to Familiar Hermosillo" },
        { 905, "Juzgado Especializado Violencia de Género Hermosillo" },
        { 276, "1er Tribunal Colegiado 1er Circuito" },
        { 277, "2do Tribunal Colegiado 1er Circuito" },
        { 175, "Secretaría General de Acuerdos Hermosillo" },

        // Agregados tras auditoría contra el catálogo oficial de ADISON (agosto
        // 2026) — juzgados de Hermosillo que nunca se habían consultado. Sí están
        // en JuzgadosHermosillo (más abajo): tienen su propio patrón de
        // JuzgadoCoincide (Penal/Laboral/Adolescentes/Ejecución de Sanciones), igual
        // que Civil/Familiar/Mercantil — antes de esto pasaban por la ruta foránea
        // (match solo por número), lo que generaba ruido constante: la materia de un
        // expediente no cambia nunca, así que un civil/mercantil del despacho jamás
        // debería "coincidir" de verdad con un juzgado Laboral o Penal, y en la
        // práctica el 100% de esos matches (102 registros históricos) eran falsos
        // positivos — ver docs/mecanica-legal-sonora.md.
        { 162, "1ro Penal Hermosillo" },
        { 163, "2do Penal Hermosillo" },
        { 164, "3ro Penal Hermosillo" },
        { 166, "5to Penal Hermosillo" },
        { 205, "Juzgado Oral Penal Hermosillo" },
        { 171, "Juzgado Adolescentes Hermosillo" },
        { 178, "Tribunal Unitario Regional Adolescentes/Penal Oral Hermosillo" },
        { 208, "Juzgado Ejecución de Sanciones Hermosillo" },
        { 322, "1er Tribunal Laboral Hermosillo" },
        { 332, "2do Tribunal Laboral Hermosillo" },
        { 333, "3er Tribunal Laboral Hermosillo" },

        // ── CAJEME (Ciudad Obregón) ────────────────────────────────────────
        { 135, "1ro Civil Cajeme" },
        { 136, "2do Civil Cajeme" },
        { 137, "3ro Civil Cajeme" },
        { 138, "4to Civil Cajeme" },
        { 139, "1ro Familiar Cajeme" },
        { 140, "2do Familiar Cajeme" },
        { 141, "3ro Familiar Cajeme" },
        { 901, "Juzgado Especial Familiar Cajeme" },
        { 142, "1ro Penal Cajeme" },
        { 232, "Juzgado Oral Penal Cajeme" },
        { 146, "2do Mixto Cajeme" },
        { 278, "1ro Mixto Cajeme" },
        { 275, "1er Tribunal Colegiado 2do Circuito" },
        { 324, "Tribunal Laboral Cajeme" },

        // ── AGUA PRIETA ───────────────────────────────────────────────────
        { 127, "Juzgado 1ro Civil/Mercantil/Penal Agua Prieta" },
        { 128, "Juzgado 1ro Mixto Agua Prieta" },
        { 230, "Juzgado Oral Penal Agua Prieta" },

        // ── ÁLAMOS ────────────────────────────────────────────────────────
        { 129, "Juzgado Mixto Álamos" },

        // ── CABORCA ───────────────────────────────────────────────────────
        { 131, "Juzgado 1ro Civil Caborca" },
        { 231, "Juzgado Oral Penal Caborca" },
        { 299, "Juzgado Mixto Especializado Caborca" },
        { 274, "1er Tribunal Colegiado Caborca" },

        // ── CANANEA ───────────────────────────────────────────────────────
        { 133, "Juzgado Mixto Cananea" },
        { 904, "Sala Oral Penal Cananea" },

        // ── CUMPAS ────────────────────────────────────────────────────────
        { 147, "Juzgado Mixto Cumpas" },

        // ── GUAYMAS ───────────────────────────────────────────────────────
        { 148, "Juzgado 1ro Civil Guaymas" },
        { 150, "Juzgado Civil/Familiar Especializado Guaymas" },
        { 207, "Juzgado 1ro Familiar Guaymas" },
        { 233, "Juzgado Oral Penal Guaymas" },
        { 325, "Tribunal Laboral Guaymas" },

        // ── HUATABAMPO ────────────────────────────────────────────────────
        { 179, "Juzgado 1ro Civil Huatabampo" },
        { 180, "Juzgado 1ro Penal Huatabampo" },
        { 262, "Sala Oral Penal Huatabampo" },

        // ── MAGDALENA ─────────────────────────────────────────────────────
        { 183, "Juzgado Mixto Magdalena" },

        // ── NAVOJOA ───────────────────────────────────────────────────────
        { 184, "Juzgado 1ro Civil Navojoa" },
        { 185, "Juzgado 1ro Familiar Navojoa" },
        { 234, "Juzgado Oral Penal Navojoa" },
        { 326, "Tribunal Laboral Navojoa" },

        // ── NOGALES ───────────────────────────────────────────────────────
        { 188, "Juzgado 1ro Civil Nogales" },
        { 189, "Juzgado 1ro Familiar Nogales" },
        { 190, "Juzgado 2do Familiar Nogales" },
        { 235, "Juzgado Oral Penal Nogales" },
        { 327, "Tribunal Laboral Nogales" },

        // ── PUERTO PEÑASCO ────────────────────────────────────────────────
        { 203, "Juzgado 1ro Civil Puerto Peñasco" },
        { 264, "Sala Oral Penal Puerto Peñasco" },
        { 328, "Tribunal Laboral Puerto Peñasco" },
        { 204, "Juzgado 1ro Penal Puerto Peñasco" },

        // ── SAHUARIPA ─────────────────────────────────────────────────────
        { 194, "Juzgado Mixto Sahuaripa" },

        // ── SIN DISTRITO CONFIRMADO ───────────────────────────────────────
        // ADISON no especifica distrito en el nombre oficial; no se confirmó su
        // ubicación, así que no entra a JuzgadosHermosillo (ruta foránea, más segura).
        { 297, "Juzgado Familiar Competencia Especializada" },

        // ── SAN LUIS RÍO COLORADO ─────────────────────────────────────────
        { 195, "Juzgado 1ro Civil San Luis Río Colorado" },
        { 206, "Juzgado Familiar San Luis Río Colorado" },
        { 302, "Juzgado Penal/Familiar San Luis Río Colorado" },
        { 236, "Juzgado Oral Penal San Luis Río Colorado" },
        { 329, "Tribunal Laboral San Luis Río Colorado" },

        // ── URES ──────────────────────────────────────────────────────────
        { 200, "Juzgado Mixto Ures" },
    };

    // IdUnidad de los juzgados de Hermosillo — donde viven los expedientes del
    // despacho. El resto son juzgados foráneos (reciben exhortos): ahí el
    // "Juzgado" registrado en el expediente no corresponde al juzgado que
    // publica el acuerdo, así que el match se hace solo por número de expediente.
    internal static readonly HashSet<int> JuzgadosHermosillo = new()
    {
        152, 153, 154, 155, 156, 157, 158, 159, 160,
        161, 174, 175, 276, 277, 296, 905, 173, 300,
        // Penal, Adolescentes, Ejecución de Sanciones y Laboral — agregados junto
        // con su patrón de JuzgadoCoincide (ver comentario en el diccionario Juzgados).
        162, 163, 164, 166, 205, 171, 178, 208, 322, 332, 333
    };

    public ScraperAcuerdosService(
        IServiceScopeFactory scopeFactory,
        ILogger<ScraperAcuerdosService> logger,
        IConfiguration config)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _config = config;
        _httpClient = new HttpClient();
        _httpClient.Timeout = TimeSpan.FromSeconds(20);
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (compatible; DespachoBot/1.0)");
    }

    // Corre varias veces al día en vez de una sola vez — ADISON sigue publicando
    // acuerdos durante el día (no todo de golpe a medianoche), así que una sola
    // corrida diaria se queda con lo que ya estaba listo esa madrugada y nunca
    // vuelve a revisar el día anterior. Horario configurable, por defecto cada
    // 2 horas (120 min) de 00:05 a 18:05 hora de Hermosillo — fuera de esa
    // ventana no corre, para no pegarle a ADISON de madrugada sin actividad real.
    // DJ-104: intervalo en minutos (no horas enteras) para poder subir la
    // frecuencia en pasos graduales (90min, 75min, 60min) sin cambiar código.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var zonaHoraria = TimeZoneInfo.FindSystemTimeZoneById("America/Hermosillo");
        var intervaloMinutos = _config.GetValue<int>("ScraperAcuerdos:IntervaloMinutos", 120);
        var horaInicio = _config.GetValue<int>("ScraperAcuerdos:HoraInicioLocal", 0);
        var horaFin = _config.GetValue<int>("ScraperAcuerdos:HoraFinLocal", 18);

        while (!stoppingToken.IsCancellationRequested)
        {
            var ahoraLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zonaHoraria);
            var proximaCorridaLocal = ProximaCorridaProgramada(ahoraLocal, horaInicio, horaFin, intervaloMinutos);
            var proximaCorridaUtc = TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(proximaCorridaLocal, DateTimeKind.Unspecified), zonaHoraria);
            var espera = proximaCorridaUtc - DateTime.UtcNow;

            if (espera > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(espera, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            try
            {
                await EjecutarScrapingConCandadoAsync(esCicloAutomaticoProgramado: true, ct: stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error durante el ciclo automático de scraping de acuerdos");
            }
        }
    }

    // Calcula la siguiente hora programada (cada intervaloMinutos, entre horaInicio
    // y horaFin, arrancando en el minuto :05) a partir de "ahora" en hora local de
    // Hermosillo. Si ya pasaron todas las corridas de hoy, programa la primera de
    // mañana.
    internal static DateTime ProximaCorridaProgramada(DateTime ahoraLocal, int horaInicio, int horaFin, int intervaloMinutos)
    {
        var hoy = ahoraLocal.Date;
        var inicioMinutos = horaInicio * 60 + 5;
        var finMinutos = horaFin * 60 + 5;

        for (var minuto = inicioMinutos; minuto <= finMinutos; minuto += intervaloMinutos)
        {
            var candidato = hoy.AddMinutes(minuto);
            if (candidato > ahoraLocal)
                return candidato;
        }

        return hoy.AddDays(1).AddMinutes(inicioMinutos);
    }

    // notificar=false guarda los acuerdos detectados (con su Confianza/Oculto reales,
    // sin alterar esa lógica) pero no envía el correo — pensado para backfills de
    // fechas atrasadas, donde escribir el registro histórico correcto no debe
    // traducirse en un correo "hoy" avisando de algo que pasó hace semanas. Por
    // default true: no cambia el comportamiento normal del ciclo automático.
    // DJ-102: expedienteIdsFiltro acota además el universo de expedientes candidatos
    // al matching (no solo qué juzgados se consultan, como ya hacía idsUnidad) --
    // usado por una corrida manual de litigante para que nunca toque ni notifique
    // sobre expedientes ajenos, aunque compartan juzgado con uno de los suyos.
    // Default null: comportamiento idéntico al de siempre para el ciclo automático
    // y los endpoints admin existentes.
    // DJ-140: esCicloAutomaticoProgramado=true SOLO lo pasa el propio timer
    // interno (ExecuteAsync) -- nunca un endpoint. Antes de esto, un admin
    // corriendo /ejecutar sin filtros quedaba indistinguible del ciclo real
    // (ambos daban Origen="Automatica"), lo que inflaba cualquier señal de
    // salud basada en "cuántas corridas Automática hubo hoy" (ver comentario
    // de DJ-139 en Jira). Default false: ningún endpoint/controller existente
    // cambia de comportamiento, solo cambia qué Origen queda escrito cuando un
    // admin fuerza una corrida completa a mano.
    // DJ-106: punto de entrada único que SIEMPRE adquiere _scrapingLock antes de
    // llamar a EjecutarScrapingAsync. Antes del candado estaba duplicado a mano en
    // los 2 sitios que sí lo respetaban (el ciclo automático y "actualizar mis
    // expedientes") y ausente en otros 3 (/ejecutar, /ejecutar-rango,
    // /colisiones-juzgado/{id}/reintentar), que podían pegarle a ADISON al mismo
    // tiempo que el ciclo automático. Todo llamador nuevo debe usar este método,
    // nunca EjecutarScrapingAsync directo.
    public async Task<ResultadoScrapingResponse> EjecutarScrapingConCandadoAsync(
        DateOnly? fechaConsulta = null, bool dryRun = false, IReadOnlySet<int>? idsUnidad = null,
        bool notificar = true, IReadOnlySet<int>? expedienteIdsFiltro = null, bool esCicloAutomaticoProgramado = false,
        CancellationToken ct = default)
    {
        await _scrapingLock.WaitAsync(ct);
        try
        {
            return await EjecutarScrapingAsync(fechaConsulta, dryRun, idsUnidad, notificar, expedienteIdsFiltro, esCicloAutomaticoProgramado);
        }
        finally
        {
            _scrapingLock.Release();
        }
    }

    public async Task<ResultadoScrapingResponse> EjecutarScrapingAsync(DateOnly? fechaConsulta = null, bool dryRun = false, IReadOnlySet<int>? idsUnidad = null, bool notificar = true, IReadOnlySet<int>? expedienteIdsFiltro = null, bool esCicloAutomaticoProgramado = false)
    {
        var zonaHoraria = TimeZoneInfo.FindSystemTimeZoneById("America/Hermosillo");
        var fecha = fechaConsulta ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zonaHoraria));
        _logger.LogInformation("Iniciando scraping de acuerdos para {Fecha} (dryRun={DryRun})", fecha, dryRun);

        // Umbral de similitud aproximada para PartesCoinciden (0.0 a 1.0) — cuando
        // la coincidencia exacta por substring falla, se acepta igual si el nombre
        // se parece lo suficiente (tolera variaciones de ortografía entre cómo el
        // despacho captura la parte y cómo la publica el juzgado, ej. "Corona" vs
        // "Coronado"). Configurable sin redeploy vía ScraperAcuerdos:UmbralSimilitudPartes.
        var umbralSimilitudPartes = _config.GetValue<double>("ScraperAcuerdos:UmbralSimilitudPartes", 0.8);

        var resultado = new ResultadoScrapingResponse { Fecha = fecha, DryRun = dryRun };

        // DJ-139: identidad de esta corrida para la bitácora de evaluación --
        // une todas las filas (una por juzgado) de la misma llamada. Origen se
        // deriva de parámetros que ya existían (no es un concepto nuevo) --
        // ver Paso 1 de la investigación de DJ-139.
        var corridaId = Guid.NewGuid();
        var fechaHoraCorrida = DateTime.UtcNow;
        var origenCorrida = ClasificarOrigenCorrida(expedienteIdsFiltro != null, notificar, esCicloAutomaticoProgramado);
        resultado.CorridaId = corridaId;

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

        // Obtener todos los números de expediente activos
        var expedientes = await context.Expedientes
            .Include(e => e.UsuarioAsignado)
            .Include(e => e.Banco)
            .Where(e => e.Estado != Models.Enums.EstadoExpediente.Cerrado)
            .Where(e => expedienteIdsFiltro == null || expedienteIdsFiltro.Contains(e.Id))
            .ToListAsync();

        resultado.ExpedientesConsultados = expedientes.Count;
        _logger.LogInformation("Expedientes activos consultados: {Count}", expedientes.Count);

        // DJ-139: solo para clasificar descartes con precisión en la bitácora --
        // nunca se usan para decidir un match real, solo para explicar por qué
        // uno no avanzó. "todosActivos" solo difiere de "expedientes" cuando
        // hay expedienteIdsFiltro (corrida manual DJ-102); si no hay filtro es
        // la misma lista, sin costo de consulta extra.
        var todosActivos = expedienteIdsFiltro != null
            ? await context.Expedientes.Where(e => e.Estado != Models.Enums.EstadoExpediente.Cerrado).ToListAsync()
            : expedientes;
        var numerosExpedientesCerrados = await context.Expedientes
            .Where(e => e.Estado == Models.Enums.EstadoExpediente.Cerrado)
            .Select(e => e.NumeroExpediente)
            .ToListAsync();

        foreach (var (idUnidad, nombreJuzgado) in Juzgados)
        {
            if (idsUnidad != null && !idsUnidad.Contains(idUnidad)) continue;

            var bitacora = new BitacoraEvaluacionScraper
            {
                CorridaId = corridaId,
                FechaHoraCorrida = fechaHoraCorrida,
                FechaConsultada = fecha,
                IdUnidad = idUnidad,
                NombreJuzgado = nombreJuzgado,
                Origen = origenCorrida,
                DryRun = dryRun
            };
            var descartesItemizados = new List<BitacoraDescarteItemizado>();

            ResultadoScrapeoJuzgado resultadoScrapeo;

            try
            {
                resultadoScrapeo = await ScrapearJuzgadoAsync(idUnidad, nombreJuzgado, fecha);
                _fallosConsecutivosPorJuzgado[idUnidad] = 0;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error scrapeando juzgado {IdUnidad}", idUnidad);
                resultado.JuzgadosConError.Add(nombreJuzgado);

                var fallos = _fallosConsecutivosPorJuzgado.GetValueOrDefault(idUnidad) + 1;
                _fallosConsecutivosPorJuzgado[idUnidad] = fallos;

                if (fallos >= UmbralFallosConsecutivos)
                {
                    _logger.LogCritical(
                        "El juzgado {IdUnidad} ({Nombre}) no responde desde hace {Fallos} intentos consecutivos",
                        idUnidad, nombreJuzgado, fallos);
                }

                bitacora.ConsultaExitosa = false;
                bitacora.MotivoFallo = ex.GetType().Name;
                resultado.Embudo.Add(AEmbudoResponse(bitacora));
                await GuardarBitacoraAsync(context, bitacora, descartesItemizados);

                await Task.Delay(TimeSpan.FromSeconds(5));
                continue;
            }

            bitacora.ConsultaExitosa = resultadoScrapeo.ConsultaExitosa;
            bitacora.MotivoFallo = resultadoScrapeo.MotivoFallo;
            bitacora.Devueltos = resultadoScrapeo.Acuerdos.Count;

            try
            {
            foreach (var acuerdo in resultadoScrapeo.Acuerdos)
            {
                AcuerdoScrapeado? nuevoAcuerdoActual = null;
                try
                {
                    // Buscar match(es) con expedientes del despacho. DJ-122: antes se usaba
                    // FirstOrDefault y se descartaba en silencio cualquier otro expediente
                    // activo que compartiera número (caso real: 7 expedientes duplicados por
                    // número, mismo litigante — ej. 476/2026 le pertenece dos veces a Mario,
                    // en juzgados distintos). Ahora se evalúan TODOS los candidatos: si el
                    // nombre o el banco solo coincide con uno, ese resuelve solo (comportamiento
                    // sin cambios); si el juzgado no alcanza a desambiguar entre 2+ candidatos
                    // del mismo litigante, cada uno recibe su propia fila y su propia
                    // clasificación independiente — nunca se cruza información entre litigantes
                    // distintos, cada candidato se evalúa contra sus propios datos.
                    List<Expediente> candidatos;
                    if (JuzgadosHermosillo.Contains(idUnidad))
                    {
                        // Juzgados de Hermosillo: match por número Y juzgado
                        candidatos = expedientes.Where(e =>
                            NormalizarNumero(e.NumeroExpediente) == NormalizarNumero(acuerdo.NumeroExpediente) &&
                            JuzgadoCoincide(e.Juzgado ?? "", nombreJuzgado)).ToList();
                    }
                    else
                    {
                        // Juzgados foráneos: match solo por número de expediente
                        // (el juzgado registrado en el expediente es el de Hermosillo, no el
                        // receptor del exhorto). El número por sí solo no basta — se repite
                        // entre juzgados de todo el estado y generó falsos positivos reales
                        // en el backfill de julio 2026. La confianza del match (comparando
                        // Partes) se evalúa más abajo, pero por ahora solo clasifica — no
                        // filtra — mientras se revisa en dry-run (ver Fase 1/Fase 2).
                        candidatos = expedientes.Where(e =>
                            NormalizarNumero(e.NumeroExpediente) == NormalizarNumero(acuerdo.NumeroExpediente)).ToList();
                    }

                    if (candidatos.Count == 0)
                    {
                        bitacora.Evaluaciones++;
                        ClasificarDescarteSinCandidato(
                            acuerdo.NumeroExpediente, idUnidad, nombreJuzgado, JuzgadosHermosillo.Contains(idUnidad),
                            expedienteIdsFiltro, expedientes, todosActivos, numerosExpedientesCerrados,
                            corridaId, fechaHoraCorrida, bitacora, descartesItemizados);
                        continue;
                    }

                    bitacora.Evaluaciones += candidatos.Count;

                    foreach (var expediente in candidatos)
                    {

                    var esForaneo = !JuzgadosHermosillo.Contains(idUnidad);
                    // Exh. (Exhorto) y Cuad. (Cuadernillo) son series de numeración propias
                    // del juzgado que recibe el exhorto / abre el cuadernillo — no la del
                    // expediente que lo originó. Que el número coincida con un expediente de
                    // Hermosillo no dice nada por sí solo: son series independientes que solo
                    // comparten número por coincidencia (ver docs/mecanica-legal-sonora.md #2,
                    // caso real exp. 476/2026 vs Exhorto 476/2026 de San Luis Río Colorado).
                    var esSerieAuxiliar = EsSerieAuxiliar(acuerdo.TipoAsunto);
                    string? confianza = null;
                    var oculto = false;

                    if (EsJurisdiccionVoluntaria(expediente.TipoJuicio))
                    {
                        // La Jurisdicción Voluntaria no es un procedimiento adversarial: no
                        // existe "parte demandada" en sentido procesal, solo un promovente
                        // (típicamente un banco) que le pide al juzgado realizar un acto. ADISON
                        // a veces solo publica al promovente (caso real: exp. 434/2026, "SE RADICA
                        // DEMANDA.- BBVA MEXICO..." sin mencionar a la parte a notificar) — ahí
                        // PartesCoinciden contra ParteDemandada solo no basta. Pero asumir que
                        // CUALQUIER acuerdo sin ese nombre es válido tampoco funciona: el exp.
                        // 368/2026 recibió una notificación real por un acuerdo de un caso de
                        // concubinato totalmente ajeno en Cajeme, que coincidió por número pero no
                        // traía ni el nombre de la parte ni el del banco. Por eso se comparan AMBOS
                        // — ParteDemandada y Banco — y basta con que cualquiera de los dos
                        // coincida para Alta confianza; si ninguno coincide, Baja, y se oculta
                        // igual que el resto del sistema (ver docs/mecanica-legal-sonora.md).
                        (confianza, oculto) = EvaluarJurisdiccionVoluntaria(
                            expediente.ParteDemandada, expediente.Banco?.Nombre, acuerdo.Partes, umbralSimilitudPartes);

                        if (dryRun)
                        {
                            var nombreBanco = expediente.Banco?.Nombre ?? "(sin banco capturado)";

                            if (esForaneo)
                                resultado.MatchesForaneosEvaluados.Add(new MatchForaneoEvaluado
                                {
                                    NumeroExpediente = expediente.NumeroExpediente,
                                    Juzgado = nombreJuzgado,
                                    ParteDemandadaExpediente = nombreBanco,
                                    PartesAcuerdo = acuerdo.Partes,
                                    Confianza = confianza,
                                    Sintesis = acuerdo.Sintesis,
                                    FechaAcuerdo = acuerdo.FechaAcuerdo
                                });
                            else
                                resultado.MatchesHermosilloEvaluados.Add(new MatchHermosilloEvaluado
                                {
                                    NumeroExpediente = expediente.NumeroExpediente,
                                    Juzgado = nombreJuzgado,
                                    ParteDemandadaExpediente = nombreBanco,
                                    PartesAcuerdo = acuerdo.Partes,
                                    Confianza = confianza,
                                    Sintesis = acuerdo.Sintesis,
                                    FechaAcuerdo = acuerdo.FechaAcuerdo
                                });
                        }
                    }
                    else if (esForaneo || esSerieAuxiliar)
                    {
                        // Verificación por Partes: el matching foráneo (y, desde aquí, el de
                        // Exh./Cuad. aunque sea Hermosillo — ver comentario en esSerieAuxiliar
                        // arriba) solo tenía número de expediente para confiar, lo que causó
                        // falsos positivos reales en el backfill de julio 2026 (ej. exp. 258/2026
                        // coincidiendo entre Tribunal Laboral Cajeme y Juzgado Oral Penal Agua
                        // Prieta).
                        confianza = PartesCoinciden(expediente.ParteDemandada, acuerdo.Partes, umbralSimilitudPartes) ? "Alta" : "Baja";

                        // DJ-122: si el nombre no coincidió pero el juzgado del acuerdo SÍ es
                        // exactamente el juzgado registrado del expediente (no cualquiera de
                        // los 55 foráneos) y el acuerdo menciona al banco del expediente, se
                        // sube a "Media" — visible y notificado como sugerencia que el
                        // litigante debe confirmar, no como certeza. Nunca se hace esto solo
                        // por banco sin juzgado confirmado (ver MencionaBancoOAlias).
                        if (confianza == "Baja" && esForaneo && !esSerieAuxiliar && expediente.Banco != null
                            && JuzgadoForaneoCoincide(expediente.Juzgado, nombreJuzgado)
                            && MencionaBancoOAlias(expediente.Banco.Nombre, acuerdo.Partes, umbralSimilitudPartes))
                        {
                            confianza = "Media";
                        }

                        // Fase 2: los de baja confianza se guardan ocultos (Opción B) — no se
                        // pierden por si el criterio se equivoca (hay casos reales que salen
                        // baja confianza solo por diferencias de formato entre cómo el despacho
                        // captura las partes y cómo las publica ADISON), pero no se notifican
                        // ni se muestran en la sección de Acuerdos hasta revisarlos. "Media" no
                        // se oculta — es una sugerencia visible que espera confirmación.
                        oculto = confianza == "Baja";

                        if (dryRun)
                        {
                            if (esForaneo)
                                resultado.MatchesForaneosEvaluados.Add(new MatchForaneoEvaluado
                                {
                                    NumeroExpediente = expediente.NumeroExpediente,
                                    Juzgado = nombreJuzgado,
                                    ParteDemandadaExpediente = expediente.ParteDemandada,
                                    PartesAcuerdo = acuerdo.Partes,
                                    Confianza = confianza,
                                    Sintesis = acuerdo.Sintesis,
                                    FechaAcuerdo = acuerdo.FechaAcuerdo
                                });
                            else
                                resultado.MatchesHermosilloEvaluados.Add(new MatchHermosilloEvaluado
                                {
                                    NumeroExpediente = expediente.NumeroExpediente,
                                    Juzgado = nombreJuzgado,
                                    ParteDemandadaExpediente = expediente.ParteDemandada,
                                    PartesAcuerdo = acuerdo.Partes,
                                    Confianza = confianza,
                                    Sintesis = acuerdo.Sintesis,
                                    FechaAcuerdo = acuerdo.FechaAcuerdo
                                });
                        }
                    }
                    else if (PartesTieneNombre(acuerdo.Partes))
                    {
                        // Hermosillo normalmente confía en número+juzgado sin verificar
                        // Partes (ver comentario en JuzgadosHermosillo) — pero esa confianza
                        // también puede fallar (hallazgo real del 20 de agosto 2026, exp.
                        // 150/2023: coincidencia de número con un caso ajeno). Cuando ADISON
                        // sí trae un nombre reconocible, vale la pena verificarlo igual que
                        // en foráneos; cuando no trae nombre (pasa seguido: "---", solo el
                        // tipo de trámite, etc.) no hay nada que comparar y se sigue confiando
                        // en número+juzgado como siempre.
                        confianza = PartesCoinciden(expediente.ParteDemandada, acuerdo.Partes, umbralSimilitudPartes) ? "Alta" : "Baja";

                        // DJ-122: aquí el juzgado y número YA coincidieron (precondición de
                        // esta ruta — ver JuzgadoCoincide en la resolución del expediente,
                        // arriba) — si el nombre no coincide pero sí el banco, se sugiere en
                        // vez de ocultar directo.
                        if (confianza == "Baja" && expediente.Banco != null
                            && MencionaBancoOAlias(expediente.Banco.Nombre, acuerdo.Partes, umbralSimilitudPartes))
                        {
                            confianza = "Media";
                        }

                        oculto = confianza == "Baja";

                        if (dryRun)
                        {
                            resultado.MatchesHermosilloEvaluados.Add(new MatchHermosilloEvaluado
                            {
                                NumeroExpediente = expediente.NumeroExpediente,
                                Juzgado = nombreJuzgado,
                                ParteDemandadaExpediente = expediente.ParteDemandada,
                                PartesAcuerdo = acuerdo.Partes,
                                Confianza = confianza,
                                Sintesis = acuerdo.Sintesis,
                                FechaAcuerdo = acuerdo.FechaAcuerdo
                            });
                        }
                    }
                    else if (dryRun)
                    {
                        // Hermosillo sin nombre en Partes: nada que verificar, se sigue
                        // confiando en número+juzgado como siempre.
                        resultado.MatchesHermosilloEvaluados.Add(new MatchHermosilloEvaluado
                        {
                            NumeroExpediente = expediente.NumeroExpediente,
                            Juzgado = nombreJuzgado,
                            ParteDemandadaExpediente = expediente.ParteDemandada,
                            PartesAcuerdo = acuerdo.Partes,
                            Confianza = null,
                            Sintesis = acuerdo.Sintesis,
                            FechaAcuerdo = acuerdo.FechaAcuerdo
                        });
                    }

                    // Verificar si ya existe este acuerdo -- ANTES del branch de dryRun
                    // (DJ-141): un dry-run debe reflejar exactamente lo que pasaría en una
                    // corrida real, y en una corrida real un acuerdo que ya existe nunca
                    // cuenta como "nuevo guardado". Antes este chequeo vivía después del
                    // continue de dryRun, así que CUALQUIER vista previa (incluyendo
                    // /auditoria-preview, de uso diario) contaba como "nuevo" a todo acuerdo
                    // que coincidiera, sin importar si llevaba semanas ya guardado -- hallazgo
                    // real al intentar usar dryRun para medir publicación tardía de ADISON.
                    var sintesisHash = ComputeSintesisHash(acuerdo.Sintesis);
                    var yaExiste = await context.AcuerdosScrapeados.AnyAsync(a =>
                        a.ExpedienteId == expediente.Id &&
                        a.FechaAcuerdo == acuerdo.FechaAcuerdo &&
                        a.SintesisHash == sintesisHash);

                    if (yaExiste)
                    {
                        bitacora.YaExistia++;
                        continue;
                    }

                    if (dryRun)
                    {
                        // DJ-139: clasifica para la bitácora igual que una corrida real,
                        // solo que nunca escribe en AcuerdosScrapeados ni envía correo --
                        // el embudo de un dry-run es exactamente el de lo que habría
                        // pasado.
                        if (oculto) bitacora.GuardadoOcultoBaja++;
                        else if (confianza == "Media") bitacora.GuardadoVisibleMedia++;
                        else bitacora.GuardadoVisibleAlta++;
                        continue;
                    }

                    // Guardar acuerdo
                    var nuevoAcuerdo = new AcuerdoScrapeado
                    {
                        ExpedienteId = expediente.Id,
                        NumeroExpediente = expediente.NumeroExpediente,
                        IdUnidad = idUnidad,
                        NombreJuzgado = nombreJuzgado,
                        Partes = acuerdo.Partes,
                        Sintesis = acuerdo.Sintesis,
                        SintesisHash = sintesisHash,
                        FechaAcuerdo = fecha,
                        NotificacionEnviada = false,
                        TipoAsunto = acuerdo.TipoAsunto,
                        // ADISON no expone el estado/ciudad destino de un exhorto — solo
                        // detectamos que hubo actividad relacionada por la síntesis; el
                        // destino se captura manualmente después si aplica
                        EsExhorto = acuerdo.Sintesis.Contains("exhorto", StringComparison.OrdinalIgnoreCase),
                        Confianza = confianza,
                        Oculto = oculto
                    };

                    context.AcuerdosScrapeados.Add(nuevoAcuerdo);
                    await context.SaveChangesAsync();
                    // DJ-139: ya se guardó -- si algo truena después de este punto
                    // (ej. al notificar), el catch de abajo sabe que el acuerdo SÍ
                    // quedó guardado, no se perdió nada.
                    nuevoAcuerdoActual = nuevoAcuerdo;

                    if (oculto) bitacora.GuardadoOcultoBaja++;
                    else if (confianza == "Media") bitacora.GuardadoVisibleMedia++;
                    else bitacora.GuardadoVisibleAlta++;

                    if (!oculto && notificar)
                    {
                        // Enviar notificación por correo
                        await EnviarNotificacionAsync(emailService, expediente, nuevoAcuerdo);
                        nuevoAcuerdo.NotificacionEnviada = true;
                        await context.SaveChangesAsync();

                        resultado.AcuerdosDetectados.Add(new AcuerdoDetectadoResumen
                        {
                            NumeroExpediente = expediente.NumeroExpediente,
                            Juzgado = nombreJuzgado,
                            Sintesis = acuerdo.Sintesis,
                            FechaAcuerdo = acuerdo.FechaAcuerdo
                        });

                        _logger.LogInformation("Acuerdo detectado: Exp {Numero} en {Juzgado}", expediente.NumeroExpediente, nombreJuzgado);
                    }
                    else if (oculto)
                    {
                        _logger.LogInformation(
                            "Acuerdo oculto (baja confianza) Exp {Numero} en {Juzgado} — no se notifica",
                            expediente.NumeroExpediente, nombreJuzgado);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "Acuerdo guardado sin notificar (notificar=false) Exp {Numero} en {Juzgado}",
                            expediente.NumeroExpediente, nombreJuzgado);
                    }
                    } // fin foreach (var expediente in candidatos) — DJ-122
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error procesando acuerdo del expediente {Numero} en juzgado {Juzgado}",
                        acuerdo.NumeroExpediente, nombreJuzgado);

                    // Si SaveChangesAsync fue lo que falló, la entidad que no se pudo
                    // guardar se queda pegada en el change tracker de EF Core -- sin
                    // esto, el siguiente SaveChangesAsync (otro acuerdo, otra bitácora)
                    // la vuelve a incluir y vuelve a fallar en cascada (hallazgo real
                    // del 3 dic 2026, ver comentario más abajo).
                    context.ChangeTracker.Clear();

                    // DJ-139: si el acuerdo ya se había guardado (nuevoAcuerdoActual != null,
                    // ej. falló solo la notificación), su categoría de Guardado* YA se contó
                    // arriba -- no se vuelve a contar aquí como descarte, porque no se
                    // descartó nada, solo falló un paso posterior. El registro itemizado
                    // igual se guarda, para que quede visible en la auditoría sin romper
                    // "cada registro en exactamente una categoría".
                    if (nuevoAcuerdoActual == null)
                        bitacora.DescartadoExcepcion++;

                    descartesItemizados.Add(new BitacoraDescarteItemizado
                    {
                        CorridaId = corridaId,
                        FechaHoraCorrida = fechaHoraCorrida,
                        IdUnidad = idUnidad,
                        NombreJuzgado = nombreJuzgado,
                        NumeroExpediente = acuerdo.NumeroExpediente,
                        Razon = "EXCEPCION",
                        // Distingue si el acuerdo ya se había guardado cuando falló (ej. al
                        // notificar) de si no se guardó nada -- sin cambiar qué pasa con el
                        // acuerdo ni con la notificación (ver docs/propuestas-tecnicas.md #7,
                        // fuera de alcance de esta historia).
                        EtapaFalla = nuevoAcuerdoActual != null ? "notificacion" : "antes_de_guardar"
                    });
                }
            }

            resultado.Embudo.Add(AEmbudoResponse(bitacora));
            resultado.DescartesItemizados.AddRange(descartesItemizados.Select(ADescarteResponse));
            await GuardarBitacoraAsync(context, bitacora, descartesItemizados);
            }
            catch (Exception ex)
            {
                // Red de seguridad por juzgado: cualquier excepción que se escape del
                // manejo por acuerdo de arriba (o de GuardarBitacoraAsync) nunca debe
                // tirar el ciclo completo. Hallazgo real del 3 dic 2026: una síntesis
                // de ADISON demasiado larga rompió el índice único de
                // AcuerdosScrapeados al guardar, y el ciclo automático se detuvo en
                // seco en el juzgado #39 de 84 cada hora durante más de 13 horas --
                // ~46 juzgados (incluyendo Nogales, Agua Prieta, Guaymas, Navojoa, San
                // Luis Río Colorado...) no se consultaron en absoluto. Con esto, un
                // juzgado problemático se salta y el resto sigue normal.
                _logger.LogError(ex, "Error inesperado procesando el juzgado {Juzgado} -- se salta este juzgado, el ciclo continúa", nombreJuzgado);
                context.ChangeTracker.Clear();
            }

            // Pausa entre juzgados para no sobrecargar el servidor
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        // DJ-102: solo una corrida real y sin ninguna restricción (ciclo automático,
        // o un admin corriendo /ejecutar sin idsUnidad) cubre de verdad TODOS los
        // juzgados -- es la única que puede actualizar con confianza "última
        // actualización" para CUALQUIER litigante. Una corrida acotada (idsUnidad y/o
        // expedienteIdsFiltro) nunca toca esta fila.
        if (!dryRun && idsUnidad == null && expedienteIdsFiltro == null)
        {
            var estado = await context.EstadosScraper.FindAsync(1);
            if (estado == null)
                context.EstadosScraper.Add(new EstadoScraper { Id = 1, UltimaCorridaCompletaEn = DateTime.UtcNow });
            else
                estado.UltimaCorridaCompletaEn = DateTime.UtcNow;
            await context.SaveChangesAsync();

            await PurgarBitacoraAsync(context);
        }

        _logger.LogInformation("Scraping completado para {Fecha}", fecha);
        return resultado;
    }

    // DJ-140: "Manual" (DJ-102, acotado a expedientes propios) siempre gana --
    // es la distinción más específica y ya existía. "Backfill" (notificar=false)
    // también es anterior a esto. El único caso nuevo es: notificar=true,
    // sin expedienteIdsFiltro, pero NO llamado por el timer interno -- un
    // admin forzando /ejecutar a mano. Antes caía en "Automatica" por descarte;
    // ahora tiene su propio valor para no mezclarse con el ciclo real.
    internal static string ClasificarOrigenCorrida(bool tieneFiltroExpedientes, bool notificar, bool esCicloAutomaticoProgramado)
    {
        if (tieneFiltroExpedientes) return "Manual";
        if (!notificar) return "Backfill";
        return esCicloAutomaticoProgramado ? "Automatica" : "ManualForzada";
    }

    // DJ-139: por qué un acuerdo sin candidato no avanzó, más allá de "no hay
    // expediente del despacho con ese número" (la inmensa mayoría, no se
    // itemiza). Compara contra listas ya cargadas una sola vez por corrida --
    // nunca decide un match real, solo explica un descarte que ya ocurrió.
    internal static void ClasificarDescarteSinCandidato(
        string numeroExpedienteAcuerdo, int idUnidad, string nombreJuzgado, bool esHermosillo,
        IReadOnlySet<int>? expedienteIdsFiltro, List<Expediente> expedientesEnAlcance, List<Expediente> todosActivos,
        List<string> numerosExpedientesCerrados, Guid corridaId, DateTime fechaHoraCorrida,
        BitacoraEvaluacionScraper bitacora, List<BitacoraDescarteItemizado> descartesItemizados)
    {
        var numeroNormalizado = NormalizarNumero(numeroExpedienteAcuerdo);

        void Itemizar(string razon) => descartesItemizados.Add(new BitacoraDescarteItemizado
        {
            CorridaId = corridaId,
            FechaHoraCorrida = fechaHoraCorrida,
            IdUnidad = idUnidad,
            NombreJuzgado = nombreJuzgado,
            NumeroExpediente = numeroExpedienteAcuerdo,
            Razon = razon
        });

        // Solo aplica a Hermosillo -- foráneo nunca exige que el juzgado
        // coincida (ver EjecutarScrapingAsync). Si el número ya coincide
        // dentro del universo usado para este match, lo único que pudo haber
        // fallado es JuzgadoCoincide.
        if (esHermosillo && expedientesEnAlcance.Any(e => NormalizarNumero(e.NumeroExpediente) == numeroNormalizado))
        {
            bitacora.DescartadoNumeroJuzgadoNoCoincide++;
            Itemizar("NUMERO_COINCIDE_JUZGADO_NO");
            return;
        }

        // Solo tiene sentido cuando esta corrida tiene expedienteIdsFiltro
        // (DJ-102) -- si coincide en el universo SIN filtro pero no en el de
        // esta corrida, es porque el filtro lo excluyó.
        if (expedienteIdsFiltro != null && todosActivos.Any(e => NormalizarNumero(e.NumeroExpediente) == numeroNormalizado))
        {
            bitacora.DescartadoFueraDeAlcanceFiltro++;
            Itemizar("FUERA_DE_ALCANCE_FILTRO");
            return;
        }

        if (numerosExpedientesCerrados.Any(n => NormalizarNumero(n) == numeroNormalizado))
        {
            bitacora.DescartadoExpedienteCerrado++;
            Itemizar("EXPEDIENTE_CERRADO");
            return;
        }

        bitacora.DescartadoSinCandidato++;
    }

    // DJ-139: escribe la fila agregada + sus descartes itemizados, o -- en
    // dry-run -- no escribe nada, solo deja un resumen en el log. Cualquier
    // fallo al escribir se captura aquí: nunca debe interrumpir ni retrasar
    // el ciclo real del scraper.
    private async Task GuardarBitacoraAsync(
        AppDbContext context, BitacoraEvaluacionScraper bitacora, List<BitacoraDescarteItemizado> descartesItemizados)
    {
        if (bitacora.DryRun)
        {
            _logger.LogInformation(
                "Embudo (dry-run) {Juzgado}: devueltos={Devueltos} evaluaciones={Evaluaciones} altaMedia={AltaAMedia} oculto={Oculto} yaExistia={YaExistia} sinCandidato={SinCandidato} otrosDescartes={OtrosDescartes}",
                bitacora.NombreJuzgado, bitacora.Devueltos, bitacora.Evaluaciones,
                bitacora.GuardadoVisibleAlta + bitacora.GuardadoVisibleMedia, bitacora.GuardadoOcultoBaja,
                bitacora.YaExistia, bitacora.DescartadoSinCandidato,
                bitacora.DescartadoNumeroJuzgadoNoCoincide + bitacora.DescartadoExpedienteCerrado +
                    bitacora.DescartadoFueraDeAlcanceFiltro + bitacora.DescartadoExcepcion);
            return;
        }

        try
        {
            context.BitacoraEvaluacionScraper.Add(bitacora);
            if (descartesItemizados.Count > 0)
                context.BitacoraDescarteItemizado.AddRange(descartesItemizados);
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo escribir la bitácora de evaluación para el juzgado {Juzgado} -- el ciclo continúa normal", bitacora.NombreJuzgado);
            context.ChangeTracker.Clear();
        }
    }

    // DJ-139: purga configurable, dentro del mismo ciclo que ya actualiza
    // EstadoScraper (solo en la corrida completa, no en cada corrida manual) --
    // sin tabla ni job nuevo. Cualquier fallo se registra y no interrumpe nada,
    // igual que GuardarBitacoraAsync.
    private async Task PurgarBitacoraAsync(AppDbContext context)
    {
        try
        {
            var retencionConteosDias = _config.GetValue<int>("BitacoraScraper:RetencionConteosDias", 180);
            var retencionDescartesDias = _config.GetValue<int>("BitacoraScraper:RetencionDescartesDias", 60);
            var limiteConteos = DateTime.UtcNow.AddDays(-retencionConteosDias);
            var limiteDescartes = DateTime.UtcNow.AddDays(-retencionDescartesDias);

            var borradosConteos = await context.BitacoraEvaluacionScraper
                .Where(b => b.FechaHoraCorrida < limiteConteos)
                .ExecuteDeleteAsync();
            var borradosDescartes = await context.BitacoraDescarteItemizado
                .Where(d => d.FechaHoraCorrida < limiteDescartes)
                .ExecuteDeleteAsync();

            if (borradosConteos > 0 || borradosDescartes > 0)
                _logger.LogInformation(
                    "Purga de bitácora del scraper: {Conteos} filas agregadas, {Descartes} descartes itemizados",
                    borradosConteos, borradosDescartes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error purgando la bitácora del scraper -- no afecta al ciclo");
        }
    }

    private static EmbudoJuzgadoResponse AEmbudoResponse(BitacoraEvaluacionScraper b) => new()
    {
        IdUnidad = b.IdUnidad,
        NombreJuzgado = b.NombreJuzgado,
        Origen = b.Origen,
        DryRun = b.DryRun,
        ConsultaExitosa = b.ConsultaExitosa,
        MotivoFallo = b.MotivoFallo,
        Devueltos = b.Devueltos,
        Evaluaciones = b.Evaluaciones,
        GuardadoVisibleAlta = b.GuardadoVisibleAlta,
        GuardadoVisibleMedia = b.GuardadoVisibleMedia,
        GuardadoOcultoBaja = b.GuardadoOcultoBaja,
        YaExistia = b.YaExistia,
        DescartadoSinCandidato = b.DescartadoSinCandidato,
        DescartadoNumeroJuzgadoNoCoincide = b.DescartadoNumeroJuzgadoNoCoincide,
        DescartadoExpedienteCerrado = b.DescartadoExpedienteCerrado,
        DescartadoFueraDeAlcanceFiltro = b.DescartadoFueraDeAlcanceFiltro,
        DescartadoExcepcion = b.DescartadoExcepcion
    };

    private static DescarteItemizadoResponse ADescarteResponse(BitacoraDescarteItemizado d) => new()
    {
        NumeroExpediente = d.NumeroExpediente,
        NombreJuzgado = d.NombreJuzgado,
        Razon = d.Razon,
        EtapaFalla = d.EtapaFalla
    };

    // DJ-139: lectura por día para DJ-140 -- por juzgado y total. Mismo formato
    // (EmbudoJuzgadoResponse) que ya usa el embudo en vivo de EjecutarScrapingAsync,
    // para que sea un solo contrato de lectura.
    public async Task<ResumenBitacoraDiaResponse> ObtenerResumenDiaAsync(DateOnly fecha)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var filas = await context.BitacoraEvaluacionScraper
            .Where(b => b.FechaConsultada == fecha)
            .OrderBy(b => b.FechaHoraCorrida)
            .ThenBy(b => b.NombreJuzgado)
            .ToListAsync();

        var porJuzgado = filas.Select(AEmbudoResponse).ToList();

        // DJ-139: BitacoraDescarteItemizado no guarda FechaConsultada directo
        // -- se liga por CorridaId a las filas agregadas del mismo día.
        var corridaIdsDelDia = filas.Select(f => f.CorridaId).Distinct().ToList();
        var descartes = await context.BitacoraDescarteItemizado
            .Where(d => corridaIdsDelDia.Contains(d.CorridaId))
            .OrderBy(d => d.FechaHoraCorrida)
            .ToListAsync();

        return new ResumenBitacoraDiaResponse
        {
            Fecha = fecha,
            PorJuzgado = porJuzgado,
            DescartesItemizados = descartes.Select(ADescarteResponse).ToList(),
            Total = new EmbudoJuzgadoResponse
            {
                Devueltos = filas.Sum(f => f.Devueltos),
                Evaluaciones = filas.Sum(f => f.Evaluaciones),
                GuardadoVisibleAlta = filas.Sum(f => f.GuardadoVisibleAlta),
                GuardadoVisibleMedia = filas.Sum(f => f.GuardadoVisibleMedia),
                GuardadoOcultoBaja = filas.Sum(f => f.GuardadoOcultoBaja),
                YaExistia = filas.Sum(f => f.YaExistia),
                DescartadoSinCandidato = filas.Sum(f => f.DescartadoSinCandidato),
                DescartadoNumeroJuzgadoNoCoincide = filas.Sum(f => f.DescartadoNumeroJuzgadoNoCoincide),
                DescartadoExpedienteCerrado = filas.Sum(f => f.DescartadoExpedienteCerrado),
                DescartadoFueraDeAlcanceFiltro = filas.Sum(f => f.DescartadoFueraDeAlcanceFiltro),
                DescartadoExcepcion = filas.Sum(f => f.DescartadoExcepcion),
                ConsultaExitosa = filas.All(f => f.ConsultaExitosa)
            }
        };
    }

    // DJ-102: "Actualizar expedientes" del litigante -- corre el scraper acotado a
    // los juzgados y expedientes propios de `usuarioId` (titular o colaborador,
    // activos), sin tocar ni notificar sobre expedientes de otros litigantes aunque
    // compartan juzgado. Siempre libera ScraperEnProgreso al terminar, con éxito o no.
    public async Task EjecutarScrapingManualAsync(int usuarioId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        try
        {
            var expedientesPropios = await AplicarFiltroExpedientesPropios(context.Expedientes, usuarioId)
                .Select(e => new { e.Id, e.Juzgado })
                .ToListAsync();

            var expedienteIds = expedientesPropios.Select(e => e.Id).ToHashSet();
            var idsUnidad = DerivarIdsUnidadParaJuzgados(expedientesPropios.Select(e => e.Juzgado));

            if (idsUnidad.Count > 0)
                await EjecutarScrapingConCandadoAsync(null, false, idsUnidad, true, expedienteIds, ct: ct);

            var usuario = await context.Usuarios.FindAsync(usuarioId);
            if (usuario != null)
            {
                usuario.UltimaConsultaScraperEn = DateTime.UtcNow;
                usuario.ScraperEnProgreso = false;
                await context.SaveChangesAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error durante la actualización manual de expedientes del usuario {UsuarioId}", usuarioId);

            var usuario = await context.Usuarios.FindAsync(usuarioId);
            if (usuario != null)
            {
                usuario.ScraperEnProgreso = false;
                await context.SaveChangesAsync();
            }
        }
    }

    // DJ-102: expedientes "propios" de un usuario para el botón "Actualizar
    // expedientes" -- titular O colaborador explícito (ExpedienteAccesos), activos.
    // Mismo predicado que ExpedientesController.GetAll usa para su vista "mis
    // expedientes" (ExpedientesController.cs:98-100), replicado aquí porque ese
    // controller no es accesible desde este servicio. Extraído como IQueryable
    // separado para poder testearlo sin correr el scraping completo (que necesita
    // HTTP real a ADISON).
    internal static IQueryable<Expediente> AplicarFiltroExpedientesPropios(IQueryable<Expediente> expedientes, int usuarioId) =>
        expedientes
            .Where(e => e.Estado != Models.Enums.EstadoExpediente.Cerrado)
            .Where(e => e.UsuarioAsignadoId == usuarioId || e.Accesos.Any(a => a.UsuarioId == usuarioId));

    // DJ-102: para cada juzgado texto-libre de un expediente, encuentra el/los
    // idUnidad del catálogo ADISON que le corresponden -- replica exactamente la
    // misma decisión Hermosillo/foráneo que usa el matching real (JuzgadoCoincide
    // para Hermosillo, JuzgadoForaneoCoincide para el resto, ver línea ~329) para que
    // los juzgados consultados sean consistentes con los que de verdad producirían
    // match para ese expediente. Pura y testeable sin BD/HTTP.
    internal static HashSet<int> DerivarIdsUnidadParaJuzgados(IEnumerable<string?> juzgadosExpedientes)
    {
        var resultado = new HashSet<int>();

        foreach (var juzgadoExp in juzgadosExpedientes.Where(j => !string.IsNullOrWhiteSpace(j)))
        {
            foreach (var (idUnidad, nombreJuzgado) in Juzgados)
            {
                var coincide = JuzgadosHermosillo.Contains(idUnidad)
                    ? JuzgadoCoincide(juzgadoExp!, nombreJuzgado)
                    : JuzgadoForaneoCoincide(juzgadoExp, nombreJuzgado);

                if (coincide) resultado.Add(idUnidad);
            }
        }

        return resultado;
    }

    // Vuelve a evaluar, con el algoritmo y umbral ACTUALES de PartesCoinciden (o de
    // EvaluarJurisdiccionVoluntaria para ese tipo de juicio, que también compara contra
    // el banco), los acuerdos que quedaron guardados ocultos por baja confianza
    // (matching foráneo o de Hermosillo — ver EjecutarScrapingAsync). El criterio se
    // sigue afinando (ver comentarios de PartesCoinciden y SimilitudMaximaSubcadena),
    // así que un ajuste no reclasifica por sí solo lo que ya se guardó antes del
    // cambio; este método cierra ese hueco sin tener que volver a scrapear ADISON.
    // Solo toca los registros que hoy están Oculto=true/Confianza=Baja — nunca los ya
    // visibles, los manuales, ni los que un litigante descartó a mano (DJ-99): un
    // descarte manual es una decisión humana explícita sobre un acuerdo que el
    // algoritmo sí consideraba relevante (Confianza normalmente "Alta" o null, no
    // "Baja") — el filtro de Confianza="Baja" ya lo excluiría casi siempre por
    // accidente, pero depender de eso sería implícito y frágil; se excluye explícito.
    //
    // DJ-122 se desplegó el 12 sep 2026 sin reevaluación retroactiva: los ocultos
    // detectados antes de esa fecha que solo mencionan al banco (sin nombre del
    // demandado) se quedaban en Baja para siempre, aunque hoy calificarían para la
    // sugerencia "Media" (casos reales confirmados 14 sep 2026: exp. 898/2026,
    // 883/2026, 1354/2025, los tres en juzgados de Hermosillo). Por eso este método
    // también reintenta el criterio de Media, no solo el de Alta.
    // 26 oct 2026: agregado el parámetro "notificar" (mismo patrón que Promover,
    // ver PATCH /acuerdos/{id}/promover) y try/catch alrededor del envío --
    // antes, con la extensión Hermosillo-sin-nombre, una corrida podía desocultar
    // varios acuerdos de golpe sin forma de revisar/aprobar el envío caso por
    // caso, y si UN correo fallaba (ej. error transitorio de Resend), la excepción
    // abortaba la función completa: los acuerdos ya guardados como visibles antes
    // del fallo se quedaban así (el SaveChangesAsync ya corrió), pero ningún
    // candidato restante del lote llegaba siquiera a evaluarse.
    public async Task<ResultadoReevaluacionResponse> ReevaluarOcultosAsync(bool dryRun = true, bool notificar = true)
    {
        var umbralSimilitudPartes = _config.GetValue<double>("ScraperAcuerdos:UmbralSimilitudPartes", 0.8);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

        var candidatos = await context.AcuerdosScrapeados
            .Include(a => a.Expediente).ThenInclude(e => e.UsuarioAsignado)
            .Include(a => a.Expediente).ThenInclude(e => e.Banco)
            .Where(a => a.Oculto && a.Confianza == "Baja" && !a.RegistradoManualmente && !a.DescartadoManualmente)
            .ToListAsync();

        var resultado = new ResultadoReevaluacionResponse
        {
            DryRun = dryRun,
            RegistrosEvaluados = candidatos.Count
        };

        // Primera pasada: decide qué cambia, sin guardar ni notificar todavía --
        // así se puede conocer el total antes de comprometerse a aplicar nada
        // (ver tope más abajo). "pendientes" son los que sí hay que guardar.
        var pendientes = new List<(AcuerdoScrapeado Acuerdo, Expediente Expediente, string NuevaConfianza)>();

        foreach (var acuerdo in candidatos)
        {
            var expediente = acuerdo.Expediente;
            if (expediente == null) continue;

            var esJurisdiccionVoluntaria = EsJurisdiccionVoluntaria(expediente.TipoJuicio);
            var esForaneo = !JuzgadosHermosillo.Contains(acuerdo.IdUnidad);
            var esSerieAuxiliar = EsSerieAuxiliar(acuerdo.TipoAsunto);

            // Jurisdicción Voluntaria se reevalúa con su propio criterio (parte O banco,
            // ver EvaluarJurisdiccionVoluntaria) — el resto sigue comparando solo contra
            // ParteDemandada, exactamente igual que antes.
            var ahoraCoincide = esJurisdiccionVoluntaria
                ? EvaluarJurisdiccionVoluntaria(expediente.ParteDemandada, expediente.Banco?.Nombre, acuerdo.Partes, umbralSimilitudPartes).Confianza == "Alta"
                : PartesCoinciden(expediente.ParteDemandada, acuerdo.Partes, umbralSimilitudPartes);

            string? nuevaConfianza = null;
            if (ahoraCoincide)
            {
                nuevaConfianza = "Alta";
            }
            else if (!esJurisdiccionVoluntaria && expediente.Banco != null)
            {
                // Mismo criterio que EjecutarScrapingAsync para clasificar Media (DJ-122):
                // foráneo puro requiere además que el juzgado del acuerdo sea exactamente
                // el registrado en el expediente; Hermosillo ya lo exige como precondición
                // para haber llegado a Confianza="Baja" en primer lugar. Los Exh./Cuad.
                // (esSerieAuxiliar) nunca califican para Media, igual que en vivo.
                var mencionaBanco = MencionaBancoOAlias(expediente.Banco.Nombre, acuerdo.Partes, umbralSimilitudPartes);

                var ahoraMedia = esSerieAuxiliar
                    ? false
                    : esForaneo
                        ? JuzgadoForaneoCoincide(expediente.Juzgado, acuerdo.NombreJuzgado) && mencionaBanco
                        : mencionaBanco;

                if (ahoraMedia) nuevaConfianza = "Media";
            }

            // Hermosillo-exacto sin ningún nombre que verificar (ej. "ESPECIAL
            // MERCANTIL - ACCIÓN EJECUCIÓN DE GARANTÍA.-", exp. 2336/2026 y
            // 2335/2026, 22-26 oct 2026): mismo criterio que la rama "sin nombre"
            // de EjecutarScrapingAsync -- si ADISON no publicó nada que
            // contradiga, no hay nada que verificar y se confía en número+juzgado
            // igual que un acuerdo nuevo. Acotado a Hermosillo a propósito: los
            // foráneos (y los Exh./Cuad., tratados como foráneos aquí) SÍ tienen
            // el riesgo ya documentado de número de orden reutilizado entre
            // juzgados distintos (ver JuzgadosHermosillo), así que ahí "sin
            // nombre" nunca debe bastar por sí solo. Vuelve a exigir
            // JuzgadoCoincide explícitamente -- a diferencia de EjecutarScrapingAsync,
            // aquí no es una precondición garantizada por un filtro previo: el
            // acuerdo pudo guardarse hace tiempo y el Juzgado del expediente
            // pudo editarse desde entonces.
            if (nuevaConfianza == null && !esJurisdiccionVoluntaria && !esForaneo && !esSerieAuxiliar
                && JuzgadoCoincide(expediente.Juzgado ?? "", acuerdo.NombreJuzgado)
                && !PartesTieneNombre(acuerdo.Partes))
            {
                nuevaConfianza = "Alta";
            }

            if (nuevaConfianza == null) continue;

            var resumen = new AcuerdoDetectadoResumen
            {
                NumeroExpediente = acuerdo.NumeroExpediente,
                Juzgado = acuerdo.NombreJuzgado,
                Sintesis = acuerdo.Sintesis,
                FechaAcuerdo = acuerdo.FechaAcuerdo
            };

            if (nuevaConfianza == "Alta")
                resultado.RegistrosDesocultados.Add(resumen);
            else
                resultado.RegistrosSugeridos.Add(resumen);

            pendientes.Add((acuerdo, expediente, nuevaConfianza));
        }

        if (dryRun) return resultado;

        // 27 oct 2026: tope de seguridad -- sin esto, un supuesto equivocado en
        // alguna de las reglas de arriba (ej. una frase genérica nueva no
        // listada, afectando muchos más acuerdos de los que midió quien hizo el
        // cambio) se aplicaría y notificaría de golpe, sin ningún punto donde
        // alguien lo revise antes de mandar correos reales en masa. El máximo
        // histórico real de esta función en un solo cierre retroactivo fue 3
        // (DJ-122, 14 sep 2026); el tope por default (10) deja margen holgado
        // para una corrida normal sin dejar pasar un volumen fuera de lo común
        // sin revisión.
        var tope = _config.GetValue<int?>("ScraperAcuerdos:TopeReevaluacionPorCorrida") ?? 10;
        var totalCambios = resultado.RegistrosDesocultados.Count + resultado.RegistrosSugeridos.Count;
        if (totalCambios > tope)
        {
            resultado.TopeExcedido = true;
            resultado.Tope = tope;
            _logger.LogWarning(
                "Reevaluación: se pidió aplicar de verdad pero {Total} candidatos superan el tope de {Tope} -- no se guardó ni se notificó nada, revisar con dryRun=true primero.",
                totalCambios, tope);
            return resultado;
        }

        foreach (var (acuerdo, expediente, nuevaConfianza) in pendientes)
        {
            acuerdo.Confianza = nuevaConfianza;
            acuerdo.Oculto = false;
            await context.SaveChangesAsync();

            if (notificar)
            {
                try
                {
                    await EnviarNotificacionAsync(emailService, expediente, acuerdo);
                    acuerdo.NotificacionEnviada = true;
                    _logger.LogInformation(
                        "Reevaluación: Exp {Numero} en {Juzgado} pasó de oculto a visible (Confianza {Confianza}) y se notificó",
                        acuerdo.NumeroExpediente, acuerdo.NombreJuzgado, nuevaConfianza);
                }
                catch (Exception ex)
                {
                    // Mismo criterio que Promover: si falla el correo, el acuerdo queda
                    // visible igual -- no se aborta el resto del lote por un fallo
                    // transitorio de un solo envío.
                    _logger.LogError(ex,
                        "Reevaluación: Exp {Numero} en {Juzgado} pasó a visible (Confianza {Confianza}) pero no se pudo notificar",
                        acuerdo.NumeroExpediente, acuerdo.NombreJuzgado, nuevaConfianza);
                }
            }
            else
            {
                // DJ-141 (mismo criterio que Promover con notificar=false):
                // NotificacionEnviada se queda en false, pero marcado como
                // intencional -- así ReintentoNotificacionesService nunca lo toca.
                acuerdo.NotificacionOmitida = true;
                _logger.LogInformation(
                    "Reevaluación: Exp {Numero} en {Juzgado} pasó de oculto a visible (Confianza {Confianza}) sin notificar",
                    acuerdo.NumeroExpediente, acuerdo.NombreJuzgado, nuevaConfianza);
            }

            await context.SaveChangesAsync();
        }

        return resultado;
    }

    // DJ-139: internal virtual únicamente para poder sustituirlo en pruebas (una
    // subclase de prueba lo sobreescribe para no pegarle a la red real) -- en
    // producción nadie lo sobreescribe, comportamiento idéntico a antes.
    internal virtual async Task<ResultadoScrapeoJuzgado> ScrapearJuzgadoAsync(
        int idUnidad, string nombreJuzgado, DateOnly fecha)
    {
        var resultado = new List<(string, string, string, DateOnly, string?)>();

        var formData = new FormUrlEncodedContent(new[]
        {
        new KeyValuePair<string, string>("Accion", "Publicacion|ListaAcuerdosController|BuscarByFecha"),
        new KeyValuePair<string, string>("IdUnidad", idUnidad.ToString()),
        new KeyValuePair<string, string>("Fecha", fecha.ToString("yyyy-MM-dd")),
    });

        // DJ-104: instrumentación de status code/latencia por petición individual
        // a ADISON — necesaria para medir tolerancia de frecuencia con datos
        // concretos (antes de esto no había ningún rastro de esto en los logs).
        // La etiqueta de paso permite filtrar los logs de Railway por etapa del
        // experimento (baseline, 90min, 75min, etc.) sin tocar código de nuevo.
        var etiquetaExperimento = _config.GetValue<string>("ScraperAcuerdos:EtiquetaExperimento") ?? "baseline";
        var cronometro = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsync(
                "https://adison.stjsonora.gob.mx/Controller/ActionController.php",
                formData);
        }
        catch (Exception ex)
        {
            cronometro.Stop();
            _logger.LogWarning(
                "ADISON {IdUnidad}: FALLO tras {LatenciaMs}ms — {TipoExcepcion} [{Paso}]",
                idUnidad, cronometro.ElapsedMilliseconds, ex.GetType().Name, etiquetaExperimento);
            throw;
        }
        cronometro.Stop();
        _logger.LogInformation(
            "ADISON {IdUnidad}: HTTP {StatusCode} en {LatenciaMs}ms [{Paso}]",
            idUnidad, (int)response.StatusCode, cronometro.ElapsedMilliseconds, etiquetaExperimento);

        // DJ-139: un HTTP no-2xx hoy se trata como "sin acuerdos" para el matching
        // (sin cambio) -- pero la bitácora necesita poder distinguirlo de un día
        // genuinamente vacío, así que se reporta el motivo al llamador.
        if (!response.IsSuccessStatusCode)
            return new ResultadoScrapeoJuzgado(resultado, false, $"HTTP_{(int)response.StatusCode}");

        var json = await response.Content.ReadAsStringAsync();

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("Resultado", out var resultadoArray))
            return new ResultadoScrapeoJuzgado(resultado, false, "RESPUESTA_SIN_RESULTADO");
        if (resultadoArray.ValueKind != JsonValueKind.Array)
            return new ResultadoScrapeoJuzgado(resultado, false, "RESULTADO_NO_ES_ARRAY");


        foreach (var item in resultadoArray.EnumerateArray())
        {
            var asunto = item.TryGetProperty("Asunto", out var a) ? a.GetString() ?? "" : "";
            var anio = item.TryGetProperty("Anio", out var an) ? an.GetString() ?? "" : "";
            var partes = item.TryGetProperty("Partes", out var p) ? p.GetString() ?? "" : "";
            var sintesis = item.TryGetProperty("Sintesis", out var s) ? s.GetString() ?? "" : "";
            var tipoAsunto = item.TryGetProperty("TipoAsunto", out var t) ? t.GetString() : null;

            // Construir número de expediente completo
            var numeroExpediente = string.IsNullOrWhiteSpace(anio) ? asunto : $"{asunto}/{anio}";

            if (string.IsNullOrWhiteSpace(asunto)) continue;

            resultado.Add((numeroExpediente, partes, sintesis, fecha, tipoAsunto));
        }

            _logger.LogInformation("Juzgado {IdUnidad}: {Count} acuerdos encontrados", idUnidad, resultado.Count);
        return new ResultadoScrapeoJuzgado(resultado, true, null);
    }

    // DJ-139: wrapper mínimo sobre la lista de acuerdos -- comunica si la
    // consulta en sí fue exitosa, sin cambiar qué acuerdos se procesan (una
    // consulta fallida siempre regresa una lista vacía, igual que hoy).
    internal record ResultadoScrapeoJuzgado(
        List<(string NumeroExpediente, string Partes, string Sintesis, DateOnly FechaAcuerdo, string? TipoAsunto)> Acuerdos,
        bool ConsultaExitosa,
        string? MotivoFallo);

    // DJ-140: wrapper público mínimo para que AcuerdosController pueda
    // notificar al promover manualmente un acuerdo oculto
    // (PATCH /acuerdos/{id}/promover, ver "promover acuerdo oculto" en DJ-140)
    // -- reusa la misma plantilla de correo que una detección normal, sin
    // duplicar el HTML en otro archivo.
    public Task EnviarNotificacionManualAsync(IEmailService emailService, Expediente expediente, AcuerdoScrapeado acuerdo) =>
        EnviarNotificacionAsync(emailService, expediente, acuerdo);

    private async Task EnviarNotificacionAsync(IEmailService emailService, Expediente expediente, AcuerdoScrapeado acuerdo)
    {
        if (expediente.UsuarioAsignado == null) return;

        // DJ-122: un acuerdo "Media" es una sugerencia, no una certeza (coincide
        // juzgado+número+banco, pero no el nombre del demandado) — se avisa igual
        // por correo, para que el litigante entre a confirmarlo o descartarlo, pero
        // con un asunto y mensaje que dejan claro que necesita revisión, no que ya
        // se confirmó.
        var esSugerido = acuerdo.Confianza == "Media";
        var asunto = ConstruirAsuntoNotificacion(expediente.NumeroExpediente, esSugerido);

        // Link directo a la sección de Acuerdos del expediente (Alta y Media
        // comparten el mismo destino) — evita que el litigante tenga que
        // buscar el expediente a mano. RutaProtegida/Login preservan este
        // destino si no hay sesión iniciada (ver frontend).
        var frontendBaseUrl = _config.GetValue<string>("Frontend:BaseUrl") ?? "https://app.acedoehijos.com";
        var urlAcuerdoEnc = System.Net.WebUtility.HtmlEncode(ConstruirUrlAcuerdo(frontendBaseUrl, expediente.Id));

        var nombreEnc = System.Net.WebUtility.HtmlEncode(expediente.UsuarioAsignado.Nombre);
        var numeroExpedienteEnc = System.Net.WebUtility.HtmlEncode(expediente.NumeroExpediente);
        var parteDemandadaEnc = System.Net.WebUtility.HtmlEncode(expediente.ParteDemandada);
        var juzgadoEnc = System.Net.WebUtility.HtmlEncode(acuerdo.NombreJuzgado);
        var partesEnc = System.Net.WebUtility.HtmlEncode(acuerdo.Partes);
        var sintesisEnc = System.Net.WebUtility.HtmlEncode(acuerdo.Sintesis);

        var contenido = $@"
    <p>Estimado(a) {nombreEnc},</p>
    {(esSugerido
        ? $"<p>El sistema encontró un acuerdo del <strong>{juzgadoEnc}</strong> que coincide en número de expediente y juzgado con uno de sus casos, pero el texto publicado no menciona al demandado por nombre — <strong>no podemos confirmar con certeza que le pertenezca</strong>. Por favor entre al expediente para confirmarlo o descartarlo:</p>"
        : $"<p>El sistema ha detectado un nuevo acuerdo publicado por el <strong>{juzgadoEnc}</strong> correspondiente al siguiente expediente a su cargo:</p>")}
    <div class='highlight'>
      <p><strong>Expediente:</strong> {numeroExpedienteEnc}</p>
      <p><strong>Parte demandada:</strong> {parteDemandadaEnc}</p>
      <p><strong>Juzgado:</strong> {juzgadoEnc}</p>
      <p><strong>Fecha del acuerdo:</strong> {acuerdo.FechaAcuerdo:dd/MM/yyyy}</p>
      <p><strong>Partes:</strong> {partesEnc}</p>
    </div>
    <p><strong>Síntesis del acuerdo:</strong></p>
    <div class='sintesis'>{sintesisEnc}</div>
    <div class='cta'><a href='{urlAcuerdoEnc}'>Ver acuerdo en el expediente</a></div>
    <p>{(esSugerido
        ? "Entre al sistema y use \"Confirmar\" si el caso es suyo, o \"Descartar\" si no lo es."
        : "Le recomendamos revisar el expediente en el sistema para tomar las acciones correspondientes.")}</p>";

        // DJ-129: el armazón visual (estilos, encabezado, firma, pie) vive en
        // PlantillaCorreo, compartido con el correo de registro manual.
        var cuerpo = PlantillaCorreo.Armar(
            esSugerido ? "Posible acuerdo — requiere confirmación" : "Nuevo acuerdo judicial detectado",
            contenido);

        await emailService.EnviarAsync(
            expediente.UsuarioAsignado.Email,
            expediente.UsuarioAsignado.Nombre,
            asunto,
            cuerpo);
    }

    // Link directo a la sección de Acuerdos del expediente (Opción A: ruta
    // protegida normal, no token de acceso temporal). El "#acuerdos" depende
    // de que el frontend tenga ese id en la sección correspondiente y maneje
    // el scroll explícito ahí — ver DetalleExpediente.jsx.
    internal static string ConstruirUrlAcuerdo(string frontendBaseUrl, int expedienteId) =>
        $"{frontendBaseUrl.TrimEnd('/')}/expedientes/{expedienteId}#acuerdos";

    // DJ-122: un acuerdo "Media" es una sugerencia, no una certeza (coincide
    // juzgado+número+banco, pero no el nombre del demandado) — el asunto deja
    // claro que necesita revisión, no que ya se confirmó.
    internal static string ConstruirAsuntoNotificacion(string numeroExpediente, bool esSugerido) =>
        esSugerido
            ? $"Posible acuerdo del expediente (Exp. {numeroExpediente}) — confirma para notificar"
            : $"Nuevo acuerdo judicial — Exp. {numeroExpediente}";

    // Huella de tamaño fijo para el índice único de AcuerdoScrapeado -- ver
    // comentario en el modelo. MD5 en minúsculas para que coincida exactamente
    // con el md5() nativo de Postgres usado en el backfill de la migración
    // (mismas filas ya existentes, mismo formato, sin tener que re-leerlas).
    internal static string ComputeSintesisHash(string sintesis)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes(sintesis));
        return Convert.ToHexStringLower(bytes);
    }

    internal static string NormalizarNumero(string numero)
    {
        var partes = numero.Trim().Replace(" ", "").Split('/', '-');
        if (partes.Length == 2)
        {
            var num = partes[0].TrimStart('0');
            var anio = partes[1].Trim();
            return $"{num}/{anio}";
        }
        return numero.Trim().ToUpperInvariant().TrimStart('0');
    }

    // ¿El expediente es de Jurisdicción Voluntaria? Comparación tolerante a mayúsculas
    // y acentos (reutiliza NormalizarTexto) porque el valor se captura a mano en el
    // despacho y no hay garantía de que siempre se escriba idéntico ("Jurisdicción
    // Voluntaria", "jurisdiccion voluntaria", etc.).
    internal static bool EsJurisdiccionVoluntaria(string? tipoJuicio)
    {
        if (string.IsNullOrWhiteSpace(tipoJuicio)) return false;
        return NormalizarTexto(tipoJuicio) == "JURISDICCION VOLUNTARIA";
    }

    // ¿El TipoAsunto que trae ADISON es una serie de numeración auxiliar (Exhorto o
    // Cuadernillo) en vez del expediente/causa principal? Esas series las numera el
    // juzgado que recibe el exhorto o abre el cuadernillo — no tienen relación con la
    // numeración del expediente original del despacho, así que coincidir en número no
    // basta para confiar (ver docs/mecanica-legal-sonora.md #2). Alcance deliberadamente
    // acotado a estas dos: ADISON usa otras abreviaturas (Toca, Leg., Amp./J.Amp.,
    // Pre., Req., "EXP. C.") cuyo significado y relación de numeración con el
    // expediente original no están confirmados, pero por ahora no se les da trato
    // especial — no se identificó un beneficio claro que lo justifique todavía (ver
    // docs/mecanica-legal-sonora.md #2 y docs/pendientes-reunion-despacho.md).
    internal static bool EsSerieAuxiliar(string? tipoAsunto)
    {
        if (string.IsNullOrWhiteSpace(tipoAsunto)) return false;
        var normalizado = tipoAsunto.Trim();
        return normalizado.Equals("Exh.", StringComparison.OrdinalIgnoreCase)
            || normalizado.Equals("Cuad.", StringComparison.OrdinalIgnoreCase);
    }

    // Confianza/Oculto para un acuerdo de Jurisdicción Voluntaria: no se sabe de
    // antemano si el texto de ADISON va a traer el nombre de la parte demandada (caso
    // normal) o solo el del banco promovente (caso exp. 434/2026, donde ADISON publicó
    // "SE RADICA DEMANDA.- BBVA MEXICO..." sin mencionar a la parte) — así que se
    // prueban los dos y basta con que cualquiera coincida para Alta. Si ninguno
    // coincide, Baja y se oculta igual que el resto del sistema: asumir válido
    // cualquier acuerdo sin nombre reconocible fue justo lo que dejó pasar la
    // notificación errónea del exp. 368/2026 (colisión de número con un caso de
    // concubinato ajeno en Cajeme, sin el nombre de la parte ni el del banco).
    internal static (string Confianza, bool Oculto) EvaluarJurisdiccionVoluntaria(
        string parteDemandada, string? nombreBanco, string partesScrapeadas, double umbralSimilitud = 0.8)
    {
        var coincide = PartesCoinciden(parteDemandada, partesScrapeadas, umbralSimilitud)
            || PartesCoinciden(nombreBanco ?? "", partesScrapeadas, umbralSimilitud);
        var confianza = coincide ? "Alta" : "Baja";
        return (confianza, confianza == "Baja");
    }

    // DJ-122: en la etapa de radicación de un Hipotecario, ADISON a veces solo
    // nombra al banco promovente, no al demandado — mismo patrón que ya resolvía
    // EvaluarJurisdiccionVoluntaria para Jurisdicción Voluntaria, aquí generalizado
    // a cualquier expediente con banco capturado. El llamador es responsable de
    // solo usar esto cuando el juzgado del acuerdo YA coincide con el registrado
    // en el expediente — el banco por sí solo, sin juzgado confirmado, no basta:
    // BBVA México es el banco del 78% del portafolio activo del despacho
    // (confirmado 11 sep 2026), así que "menciona BBVA" sin más contexto generaría
    // demasiados falsos positivos (medido: <1% de colisiones de número con
    // juzgado ajeno también mencionan BBVA, pero a escala estatal no es cero).
    internal static bool MencionaBancoOAlias(string nombreBanco, string partesScrapeadas, double umbralSimilitud = 0.8)
    {
        if (PartesCoinciden(nombreBanco, partesScrapeadas, umbralSimilitud)) return true;

        // Bancomer se fusionó/renombró a BBVA México hace años, pero muchos
        // acuerdos de ADISON siguen usando el nombre viejo — confirmado con datos
        // reales: 13 de 48 menciones de "Bancomer" corresponden a expedientes con
        // Banco = "BBVA México" (11 sep 2026). No es un alias genérico de
        // cualquier banco, solo de esta correspondencia específica.
        if (NormalizarTexto(nombreBanco) == "BBVA MEXICO")
            return PartesCoinciden("BANCOMER", partesScrapeadas, umbralSimilitud);

        // DJ-125: investigado si hacía falta repetir este patrón para otros bancos
        // del portafolio real (6 oct 2026) -- sin evidencia que lo justifique, no
        // se agregó ningún alias más:
        // - Scotiabank (21 expedientes, 10 acuerdos reales encontrados): en los 10,
        //   ADISON ya nombra al demandado junto al banco ("SCOTIABANK INVERLAT,
        //   S.A. VS [demandado]") -- PartesCoinciden ya resuelve esos casos por el
        //   nombre del demandado, y "Scotiabank" ya es subcadena literal de lo que
        //   escribe ADISON, así que ni siquiera hace falta un alias para el banco.
        // - Banco Nacional de México (1 expediente, el único acuerdo real
        //   encontrado): mismo patrón, demandado nombrado junto al banco. Con un
        //   solo expediente no hay base estadística para decidir un alias, y el
        //   único caso real tampoco lo necesitaría. ADISON usa la razón social
        //   completa ("BANCO NACIONAL DE MEXICO"), nunca "BANAMEX", en los datos
        //   reales disponibles.
        // - HSBC/Banco Azteca/Santander: sin acuerdos reales suficientes para medir.
        // El patrón que sí justificó el alias de Bancomer (ADISON nombra SOLO al
        // banco, nunca al demandado, típico de la etapa de radicación) no se ha
        // repetido todavía con ningún otro banco del portafolio real -- revisar de
        // nuevo si el portafolio de alguno de estos bancos crece y aparece ese
        // patrón en datos reales, no antes.
        return false;
    }

    // DJ-118 (diseño de la investigación DJ-107): conectores gramaticales típicos
    // de ADISON que preceden directamente al nombre real de una parte.
    private static readonly string[] ConectoresDeNombre = { "VS", "A BIENES DE", "PROMOVIDO POR", "EN CONTRA DE" };

    // ¿El texto de "Partes" que trae ADISON parece traer al menos un nombre de
    // persona o empresa, o es solo texto genérico ("---", tipo de trámite sin
    // nombres, etc.)? Si no hay nombre, no hay nada que verificar contra
    // ParteDemandada — se sigue confiando en número+juzgado como antes.
    //
    // DJ-118 (enfoque híbrido de la investigación DJ-107, medido contra 32
    // registros reales: el patrón anterior de "solo texto después del último
    // guion" acertaba 75% (24/32), con 8 errores de dos causas repetidas):
    //
    // 1. Conectores explícitos primero (VS / A BIENES DE / PROMOVIDO POR / EN
    //    CONTRA DE) — es la señal más confiable de que sigue un nombre real, sin
    //    depender de dónde caiga (o no) un guion. Corrige los 4 falsos positivos
    //    del patrón anterior (texto SIN ningún guion + terminología genérica de
    //    2+ palabras largas colándose como si fuera nombre — casos reales:
    //    "CAUSA PENAL 1733/2026 ADULTO A.T.R.", boilerplate de exhorto foráneo
    //    tipo "EN CUADERNO FORMADO CON MOTIVO DEL EXHORTO REMITIDO POR EL
    //    JUZGADO...").
    // 2. Si no hay conector, respaldo por guion — pero corrigiendo el error del
    //    patrón anterior: un guion final tipo "...NOMBRE.-" es un TERMINADOR de
    //    la oración, no el separador antes del nombre (el nombre real queda
    //    ANTES de ese guion, no después). Se recorren los guiones de atrás hacia
    //    adelante, descartando cualquiera sin contenido real después (un
    //    terminador) hasta encontrar uno con contenido, o quedarse sin guiones
    //    útiles. Corrige los 4 falsos negativos del patrón anterior (casos
    //    reales: "JURISDICCIÓN VOLUNTARIA (ACCIÓN DECLARATIVO DE
    //    PROPIEDAD).- VICENTE IBARRA OLIVAS.-", "SUMARIO CIVIL .- FRANCISCO
    //    ALBERTO GOVEA OCAMPO.- " — en ambos el patrón anterior tomaba el texto
    //    después del guion final, que está vacío, y perdía el nombre real que
    //    queda justo antes).
    //
    // DJ-131 (hallazgo de DJ-130, 8-9 de octubre de 2026): caso que DJ-118 dejó
    // documentado como residual sin resolver -- cuando el contenido después de
    // un guion real (no terminador) es terminología genérica del tipo de
    // acción que por casualidad tiene 2+ palabras largas (ej. "ORAL MERCANTIL
    // - ACCIÓN PAGO DE PESOS." — un registro real donde ADISON aún no había
    // publicado el nombre de las partes). Ni el conector ni el manejo de
    // terminador detectan esto, porque el guion SÍ tiene contenido real
    // después — solo que ese contenido no es un nombre. Se resuelve quitando
    // las frases genéricas ya conocidas antes de contar palabras (ver
    // FrasesGenericasConocidas y QuitarFrasesGenericasConocidas abajo) --
    // sigue sin cubrir frases genéricas nuevas que no se hayan medido todavía
    // (ver docs/investigacion-frases-genericas.md, DJ-131 Parte 2).
    internal static bool PartesTieneNombre(string partes)
    {
        if (string.IsNullOrWhiteSpace(partes)) return false;

        if (SigueUnNombreDespuesDeUnConector(partes)) return true;

        var candidato = ObtenerUltimoSegmentoConContenido(partes);
        return candidato != null && TieneFragmentoDeNombre(candidato);
    }

    // DJ-133: extraído de PartesTieneNombre sin cambiar su comportamiento (mismos
    // límites de recorrido, mismos caracteres de recorte) para que
    // FrasesGenericasCandidatasService pueda reutilizar exactamente la misma
    // definición de "candidato" -- ver docs/investigacion-frases-genericas.md.
    // Recorre los segmentos separados por guion de atrás hacia adelante,
    // descartando cualquiera vacío tras recortar (un guion terminador, no
    // separador) hasta encontrar el primero con contenido real, o se queda sin
    // ninguno.
    internal static string? ObtenerUltimoSegmentoConContenido(string partes)
    {
        var segmentos = partes.Split('-');
        for (var i = segmentos.Length - 1; i >= 1; i--)
        {
            var candidato = segmentos[i].Trim(' ', '.', '\t');
            if (candidato.Length == 0) continue; // guion terminador, no separador

            return candidato;
        }

        return null;
    }

    internal static bool SigueUnNombreDespuesDeUnConector(string partes)
    {
        var normalizado = NormalizarTexto(partes);
        foreach (var conector in ConectoresDeNombre)
        {
            var patron = $@"\b{System.Text.RegularExpressions.Regex.Escape(conector)}\b";
            var match = System.Text.RegularExpressions.Regex.Match(normalizado, patron);
            if (!match.Success) continue;

            var despues = normalizado[(match.Index + match.Length)..];
            // El conector mismo ya es la señal fuerte -- basta 1 palabra larga
            // después (a diferencia del respaldo por guion, que exige 2+ por ser
            // una señal más débil).
            if (System.Text.RegularExpressions.Regex.IsMatch(despues, @"[A-Za-zÁÉÍÓÚÑáéíóúñ]{4,}"))
                return true;
        }
        return false;
    }

    // DJ-131: frases genéricas que ADISON usa para describir el tipo de
    // trámite -- el respaldo de "2+ palabras largas" de abajo las confundía
    // con un nombre real porque coincidentalmente tienen la forma correcta
    // sin serlo (caso real que lo delató, DJ-130: "ACCIÓN PAGO DE PESOS", 13
    // acuerdos, 8 expedientes). Medidas contra los 4,600 acuerdos reales de
    // AcuerdosScrapeados (9 de octubre de 2026): cada frase aquí aparece
    // repetida en 3 o más expedientes distintos, con partes demandadas
    // distintas -- un nombre real de persona casi nunca coincide así entre
    // casos ajenos (confirmado con los mismos datos: nombres reales que se
    // repiten lo hacen dentro de UN mismo expediente, nunca entre varios).
    //
    // Se excluyen a propósito nombres de banco o empresa que también se
    // repiten legítimamente entre expedientes (ej. "BBVA MEXICO, S.A.", 12
    // apariciones en 8 expedientes) -- esos sí son información real que vale
    // la pena verificar (ver MencionaBancoOAlias), no ruido. Mismo criterio
    // conservador que el alias de Bancomer ahí: solo frases respaldadas por
    // evidencia real medida, nunca una lista inventada de antemano.
    //
    // No cubre frases genéricas futuras que no se hayan medido todavía -- ver
    // docs/investigacion-frases-genericas.md (DJ-131 Parte 2) para una
    // propuesta de detección automática de ese caso, sin implementar aún.
    internal static readonly string[] FrasesGenericasConocidas =
    {
        "JUICIO ORAL",
        "DIVORCIO INCAUSADO",
        "ACCION CAMBIARIA DIRECTA",
        "JUICIO DE GARANTIA",
        "ACCION EJECUCION DE GARANTIA",
        "ACCION PAGO DE PESOS",
        "ORAL MERCANTIL",
        "EJECUTIVO MERCANTIL",
        "ORAL SOBRE CUESTIONES FAMILIARES",
        "ORAL DE ALIMENTOS",
        "SUCESORIO INTESTAMENTARIO",
        "ORDINARIO CIVIL",
        "DIVORCIO VOLUNTARIO",
        "CUADERNO DE EXHORTO",
        "ACCION CAUSAL",
        "INDEMNIZACION CONSTITUCIONAL",
        "ACCION ACREDITAR HECHOS PROPIEDAD",
        "JUICIO DE AMPARO",
        "PRESCRIPCION POSITIVA",
        "ORDINARIO FAMILIAR",
        "ESPECIAL HIPOTECARIO",
        "DESIGNACION DE BENEFICIARIOS",
        "PERDIDA DE LA PATRIA POTESTAD",
        "ACCION PERSONAL Y REAL",
        "DESPIDO INJUSTIFICADO",
        "OTROS CIVIL",
        "ORAL FAMILIAR",
        "PROVIDENCIAS CAUTELARES Y MEDIDAS URGENTES FAMILIAR",
        "JURISDICCION VOLUNTARIA FAMILIAR",
        "NOTIFICACION AVISO DE RESCISION",
        "SUCESORIO TESTAMENTARIO",
        "ORDINARIO CIVIL (DIVORCIO INCAUSADO)",
        "ADOPCION PLENA",
    };

    // DJ-131: quita las frases genéricas conocidas del texto (ya normalizado:
    // sin acentos, en mayúsculas) ANTES de contar palabras -- así un nombre
    // real que viniera junto a una de estas frases (ej. "ACCIÓN PAGO DE
    // PESOS.- NOMBRE APELLIDO APELLIDO") sigue detectándose bien. Compara
    // siempre la frase COMPLETA, con límites de palabra, nunca una palabra
    // suelta de la frase -- para que una palabra común de la lista (ej.
    // "PAGO") no borre pedazos de un nombre real que la contenga por
    // coincidencia.
    private static string QuitarFrasesGenericasConocidas(string textoNormalizado)
    {
        var resultado = textoNormalizado;
        foreach (var frase in FrasesGenericasConocidas)
        {
            resultado = System.Text.RegularExpressions.Regex.Replace(
                resultado, $@"\b{System.Text.RegularExpressions.Regex.Escape(frase)}\b", " ");
        }
        return resultado;
    }

    private static bool TieneFragmentoDeNombre(string texto)
    {
        var sinFrasesGenericas = QuitarFrasesGenericasConocidas(NormalizarTexto(texto));
        var palabras = System.Text.RegularExpressions.Regex.Matches(sinFrasesGenericas, @"[A-Za-zÁÉÍÓÚÑáéíóúñ]{4,}");
        return palabras.Count >= 2;
    }

    // Confianza del match foráneo (no se puede comparar el juzgado ahí, a
    // diferencia de Hermosillo): ¿el texto de "partes" que trae ADISON menciona
    // a la parte demandada del expediente? (comparación laxa: sin acentos ni
    // mayúsculas ni espacios de más, buscada como substring). No es infalible
    // (hay variaciones de captura, ej. "Vanesa" vs "Vanezza"), pero reduce el
    // ruido de coincidencias que son solo por número y no tienen relación real.
    // Solo clasifica (Alta/Baja) — no filtra nada todavía, ver Fase 1/Fase 2.
    //
    // DJ-79: cuando ParteDemandada tiene varios nombres unidos por "Y" (ej. "Juan
    // Perez Y Maria Lopez"), cada nombre se evalúa por separado contra el texto
    // completo de ADISON — sin dividir ese lado — para que ni el separador que use
    // ADISON (coma en vez de "Y") ni el orden en que liste a las partes afecten el
    // resultado. Caso real que lo motivó: invertir el orden de dos nombres hacía
    // caer la similitud del texto completo de 0.92 a 0.58 y perdía el match aunque
    // fueran las mismas dos personas. Solo se confía en un fragmento de una sola
    // palabra si no queda ningún fragmento de 2+ palabras — un apellido o nombre de
    // pila suelto es demasiado común para decidir por sí solo (casos reales:
    // "ANA" hace match trivial dentro de "LILIANA" por coincidencia de substring;
    // "IBARRA"/"OCHOA" sueltos aparecen pegados a personas de un divorcio ajeno —
    // ver PartesCoinciden_FragmentoCortoComunLILIANAvsANA_RegresaFalse y
    // PartesCoinciden_ApellidosComunesEnPersonasDistintas_RegresaFalse).
    internal static bool PartesCoinciden(string parteDemandada, string partesScrapeadas, double umbralSimilitud = 0.8)
    {
        if (string.IsNullOrWhiteSpace(parteDemandada) || string.IsNullOrWhiteSpace(partesScrapeadas))
            return false;

        var parteRelevante = QuitarSufijoOtroDemandado(parteDemandada);
        var textoNormalizado = NormalizarTexto(partesScrapeadas);

        bool NombreIndividualCoincide(string nombre)
        {
            var patronNormalizado = NormalizarTexto(nombre);
            if (textoNormalizado.Contains(patronNormalizado)) return true;

            // DJ-144: mismas palabras, orden distinto (ADISON a veces publica los
            // apellidos antes del nombre) -- antes de caer a la tolerancia de
            // ortografía, que compara el nombre como una sola cadena contigua y por
            // eso es sensible al orden.
            if (CoincidenMismasPalabrasOrdenDistinto(patronNormalizado, textoNormalizado)) return true;

            // La coincidencia exacta por substring falló — antes de descartar el
            // match, probar tolerancia a variaciones de ortografía entre cómo el
            // despacho captura la parte y cómo la publica el juzgado (ej. "Corona"
            // vs "Coronado" — hallazgo real del 20 de agosto 2026, exp. 127/2023).
            return SimilitudMaximaSubcadena(patronNormalizado, textoNormalizado) >= umbralSimilitud;
        }

        var nombres = System.Text.RegularExpressions.Regex
            .Split(parteRelevante, @"\s*,\s*|\s+Y\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        var nombresConfiables = nombres.Where(EsNombreConfiable).ToList();

        // Si ningún fragmento tiene 2+ palabras (ej. "Juan Y Ana", puros nombres de
        // pila sueltos), no hay nada confiable que evaluar por separado — se cae a
        // comparar el texto completo unido, como se hacía antes de DJ-79.
        if (nombresConfiables.Count == 0)
            return NombreIndividualCoincide(parteRelevante);

        return nombresConfiables.Any(NombreIndividualCoincide);
    }

    // DJ-140: variante de PartesCoinciden que regresa el puntaje máximo (0.0 a
    // 1.0) en vez de un bool -- para la Cola 2 del reporte de auditoría
    // (ocultos foráneos cuyo nombre "casi" coincide, justo debajo del umbral
    // real). Misma lógica de fragmentos exacta; nunca decide un match real,
    // solo reporta qué tan cerca estuvo.
    internal static double PuntajeMaximoSimilitud(string parteDemandada, string partesScrapeadas)
    {
        if (string.IsNullOrWhiteSpace(parteDemandada) || string.IsNullOrWhiteSpace(partesScrapeadas))
            return 0.0;

        var parteRelevante = QuitarSufijoOtroDemandado(parteDemandada);
        var textoNormalizado = NormalizarTexto(partesScrapeadas);

        double PuntajeIndividual(string nombre)
        {
            var patronNormalizado = NormalizarTexto(nombre);
            if (textoNormalizado.Contains(patronNormalizado)) return 1.0;
            // DJ-144: mismo criterio de orden distinto que PartesCoinciden, para que
            // este reporte no marque como "casi coincide" algo que ya cuenta como match.
            if (CoincidenMismasPalabrasOrdenDistinto(patronNormalizado, textoNormalizado)) return 1.0;
            return SimilitudMaximaSubcadena(patronNormalizado, textoNormalizado);
        }

        var nombres = System.Text.RegularExpressions.Regex
            .Split(parteRelevante, @"\s*,\s*|\s+Y\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        var nombresConfiables = nombres.Where(EsNombreConfiable).ToList();

        if (nombresConfiables.Count == 0)
            return PuntajeIndividual(parteRelevante);

        return nombresConfiables.Max(PuntajeIndividual);
    }

    private static bool EsNombreConfiable(string nombre) =>
        nombre.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2;

    // DJ-144: SimilitudMaximaSubcadena compara el nombre completo como UNA sola
    // cadena contra una ventana contigua del texto -- si ADISON publica las
    // mismas palabras en otro orden (caso real confirmado: exp. 43/2024, "Pedro
    // Nuñez Mendez" vs "PEDRO MENDEZ NUÑEZ", puntaje medido 0.6667 contra el
    // umbral 0.8), la distancia de edición crece aunque sea la misma persona.
    // Esto exige que TODAS las palabras de 4+ letras del patrón aparezcan como
    // subcadena en el texto, sin importar el orden -- más estricto que un
    // fragmento suelto (debe estar el conjunto completo, no basta una sola
    // palabra), así que no reabre el riesgo ya documentado de "ANA" en "LILIANA"
    // o apellidos comunes sueltos (EsNombreConfiable ya exige 2+ palabras antes
    // de llegar aquí, y esto exige 2+ palabras de 4+ letras en particular).
    // No resuelve el caso donde además falta una palabra completa del nombre
    // (ej. se omitió un segundo nombre) -- eso es un problema distinto, fuera
    // de alcance de DJ-144.
    internal static bool CoincidenMismasPalabrasOrdenDistinto(string patronNormalizado, string textoNormalizado)
    {
        var palabras = System.Text.RegularExpressions.Regex
            .Matches(patronNormalizado, @"[A-Za-zÁÉÍÓÚÑáéíóúñ]{4,}")
            .Select(m => m.Value)
            .Distinct()
            .ToList();

        if (palabras.Count < 2) return false;

        // Límite de palabra, no subcadena cruda -- Contains() simple haría que
        // "CORONA" cuente como presente dentro de "CORONADO" (son personas
        // distintas, o cuando sí lo son la variante de ortografía ya la cubre
        // SimilitudMaximaSubcadena con su propio umbral). Encontrado al wirear
        // este método a PartesCoinciden (DJ-144): rompía
        // PartesCoinciden_UmbralMasAlto_YaNoAceptaLaVariacionDeOrtografia porque
        // ignoraba el umbral por completo en ese caso.
        return palabras.All(p =>
            System.Text.RegularExpressions.Regex.IsMatch(textoNormalizado, $@"\b{System.Text.RegularExpressions.Regex.Escape(p)}\b"));
    }

    // Busca, dentro de "texto", la subcadena (de CUALQUIER longitud, no solo la
    // de "patron") que más se le parezca — a diferencia de comparar ventanas de
    // longitud fija, esto sí maneja bien inserciones/omisiones en medio del
    // nombre (ej. "CORONA" vs "CORONADO": la ventana de longitud fija corta mal
    // el resto del nombre y da una similitud artificialmente baja). Es la técnica
    // estándar de "coincidencia aproximada de subcadena": una fila de Levenshtein
    // donde empezar en cualquier punto de "texto" no cuesta nada, y se toma el
    // mínimo de la última fila (terminar en cualquier punto tampoco cuesta).
    internal static double SimilitudMaximaSubcadena(string patron, string texto)
    {
        if (string.IsNullOrEmpty(patron) || string.IsNullOrEmpty(texto)) return 0.0;

        var m = patron.Length;
        var n = texto.Length;
        var anterior = new int[n + 1];
        var actual = new int[n + 1];

        for (var i = 1; i <= m; i++)
        {
            actual[0] = i;
            for (var j = 1; j <= n; j++)
            {
                var costo = patron[i - 1] == texto[j - 1] ? 0 : 1;
                actual[j] = Math.Min(Math.Min(anterior[j] + 1, actual[j - 1] + 1), anterior[j - 1] + costo);
            }
            (anterior, actual) = (actual, anterior);
        }

        var mejorDistancia = int.MaxValue;
        for (var j = 0; j <= n; j++)
            if (anterior[j] < mejorDistancia) mejorDistancia = anterior[j];

        return 1.0 - (double)mejorDistancia / m;
    }

    // % de similitud (0.0 a 1.0) entre dos textos de longitud comparable, basado
    // en distancia de Levenshtein normalizada por la longitud del más largo.
    internal static double Similitud(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 1.0;
        var maxLen = Math.Max(a.Length, b.Length);
        if (maxLen == 0) return 1.0;
        return 1.0 - (double)DistanciaLevenshtein(a, b) / maxLen;
    }

    private static int DistanciaLevenshtein(string a, string b)
    {
        var dp = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) dp[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) dp[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var costo = a[i - 1] == b[j - 1] ? 0 : 1;
                dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + costo);
            }
        }

        return dp[a.Length, b.Length];
    }

    // "Y OTRA"/"Y OTRO"/"Y OTROS"/"Y OTRAS" es un sufijo genérico que el despacho
    // usa al capturar ParteDemandada cuando hay codemandados sin nombrar — pero
    // ADISON sí los nombra explícitamente, así que ese sufijo nunca aparece tal
    // cual en el texto de "partes" aunque sea el mismo caso. Comparamos solo lo
    // que viene antes del sufijo (validado con datos reales de julio 2026: 1 de
    // 273 matches foráneos pasó de Baja a Alta con este ajuste, sin generar
    // nuevos falsos positivos en el resto).
    // Quita "de lo"/"de la" como relleno gramatical entre dos palabras del nombre
    // de un juzgado (ej. "oral de lo mercantil" -> "oral mercantil"). Usa límites
    // de palabra (\b) para no comerse texto por accidente si "de lo"/"de la"
    // aparecieran pegados a otra palabra.
    private static string QuitarRellenoDeLo(string juzgado)
    {
        var sinRelleno = System.Text.RegularExpressions.Regex.Replace(
            juzgado, @"\bde\s+l[oa]\b", " ");
        return System.Text.RegularExpressions.Regex.Replace(sinRelleno, @"\s+", " ").Trim();
    }

    private static string QuitarSufijoOtroDemandado(string parteDemandada)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            parteDemandada, @"^(.*?)\s+Y\s+OTR[OA]S?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : parteDemandada;
    }

    internal static string NormalizarTexto(string texto)
    {
        var normalizado = texto.Trim().ToUpperInvariant();
        var sinAcentos = string.Concat(
            normalizado.Normalize(System.Text.NormalizationForm.FormD)
                .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark));
        return System.Text.RegularExpressions.Regex.Replace(sinAcentos, @"\s+", " ");
    }

    internal static bool JuzgadoCoincide(string juzgadoExpediente, string nombreJuzgadoScrapeado)
    {
        if (string.IsNullOrWhiteSpace(juzgadoExpediente)) return false;

        // "de lo"/"de la" es relleno gramatical que a veces se captura y a veces no
        // (ej. "Segundo Oral Mercantil" vs "Segundo Oral DE LO Mercantil" — mismo
        // juzgado). Se quita antes de comparar para que ningún patrón de abajo
        // tenga que anticipar cada variante de redacción posible — caso real que
        // lo destapó: 28 expedientes activos de Mario con "SEGUNDO ORAL DE LO
        // MERCANTIL" nunca hicieron match con ningún acuerdo de ese juzgado,
        // 1 de septiembre de 2026.
        var exp = QuitarRellenoDeLo(juzgadoExpediente.Trim().ToLowerInvariant());
        var scr = QuitarRellenoDeLo(nombreJuzgadoScrapeado.Trim().ToLowerInvariant());

        // Mapeo directo
        if (exp.Contains("1ro civil") || exp.Contains("primero civil"))
            return scr.Contains("1ro civil");
        if (exp.Contains("2do civil") || exp.Contains("segundo civil"))
            return scr.Contains("2do civil");
        if (exp.Contains("3ro civil") || exp.Contains("tercero civil"))
            return scr.Contains("3ro civil");
        // Oral Mercantil es un juzgado distinto al Mercantil tradicional (mismo
        // número de juzgado, pero ramo y numeración de expedientes independientes)
        // — "oral" nunca debe cruzarse con "no oral", en ningún sentido.
        if (exp.Contains("1ro oral mercantil") || exp.Contains("primero oral mercantil"))
            return scr.Contains("1ro oral mercantil");
        if (exp.Contains("1ro mercantil") || exp.Contains("primero mercantil"))
            return scr.Contains("1ro mercantil") && !scr.Contains("oral");
        if (exp.Contains("2do oral mercantil") || exp.Contains("2do oral mecantil") || exp.Contains("segundo oral mercantil"))
            return scr.Contains("2do oral mercantil");
        if (exp.Contains("2do mercantil") || exp.Contains("segundo mercantil"))
            return scr.Contains("2do mercantil") && !scr.Contains("oral");
        if (exp.Contains("3ro mercantil") || exp.Contains("tercero mercantil"))
            return scr.Contains("3ro mercantil");
        if (exp.Contains("4to mercantil") || exp.Contains("cuarto mercantil"))
            return scr.Contains("4to mercantil");
        if (exp.Contains("1ro familiar") || exp.Contains("primero familiar"))
            return scr.Contains("1ro familiar");
        if (exp.Contains("2do familiar") || exp.Contains("segundo familiar"))
            return scr.Contains("2do familiar");
        if (exp.Contains("3ro familiar") || exp.Contains("tercero familiar"))
            return scr.Contains("3ro familiar");
        if (exp.Contains("4to familiar") || exp.Contains("cuarto familiar"))
            return scr.Contains("4to familiar");
        if (exp.Contains("arrendamiento"))
            return scr.Contains("arrendamiento");
        if (exp.Contains("1er tribunal colegiado") || exp.Contains("primer tribunal colegiado") || exp.Contains("1ro tribunal colegiado"))
            return scr.Contains("1er tribunal colegiado");
        if (exp.Contains("2do tribunal colegiado") || exp.Contains("segundo tribunal colegiado"))
            return scr.Contains("2do tribunal colegiado");
        if (exp.Contains("secretaría general") || exp.Contains("secretaria general"))
            return scr.Contains("secretaría general");

        // Penal, Adolescentes, Ejecución de Sanciones y Laboral: mismo criterio que
        // arriba — la materia de un expediente es fija, así que estos patrones nunca
        // deberían cruzarse con Civil/Mercantil/Familiar ni entre ellos mismos.
        // DJ-140: "tribunal unitario" va ANTES que "oral penal"/"penal oral" a
        // propósito -- el nombre real completo del juzgado ("Tribunal Unitario
        // Regional Adolescentes/Penal Oral Hermosillo") contiene literalmente
        // "penal oral", así que si el patrón de abajo se evaluara primero, le
        // ganaba el paso y "tribunal unitario" nunca se alcanzaba (encontrado
        // por TodosLosJuzgadosDeHermosillo_CoincidenConsigoMismos: ni el
        // juzgado 178 coincidía consigo mismo con el orden anterior).
        if (exp.Contains("tribunal unitario") || exp.Contains("regional adolescentes"))
            return scr.Contains("tribunal unitario regional");
        if (exp.Contains("oral penal") || exp.Contains("penal oral"))
            return scr.Contains("oral penal");
        if (exp.Contains("1ro penal") || exp.Contains("primero penal"))
            return scr.Contains("1ro penal") && !scr.Contains("oral");
        if (exp.Contains("2do penal") || exp.Contains("segundo penal"))
            return scr.Contains("2do penal") && !scr.Contains("oral");
        if (exp.Contains("3ro penal") || exp.Contains("tercero penal"))
            return scr.Contains("3ro penal") && !scr.Contains("oral");
        if (exp.Contains("5to penal") || exp.Contains("quinto penal"))
            return scr.Contains("5to penal") && !scr.Contains("oral");
        if (exp.Contains("adolescentes"))
            return scr.Contains("adolescentes") && !scr.Contains("tribunal unitario");
        // DJ-140: faltaba desde la misma auditoría de agosto 2026 que agregó
        // Penal/Laboral/Adolescentes/Ejecución -- sin este patrón, ningún
        // acuerdo del Juzgado Especializado de Violencia de Género podía
        // coincidir jamás, sin importar qué tan bien estuviera capturado el
        // expediente (siempre caía en el "return false" del final, y de ahí
        // a NUMERO_COINCIDE_JUZGADO_NO si el número coincidía -- encontrado
        // al auditar los 29 juzgados de JuzgadosHermosillo contra los
        // patrones de aquí abajo, ninguno de los otros 28 tenía este hueco).
        if (exp.Contains("violencia de género") || exp.Contains("violencia de genero"))
            return scr.Contains("violencia de género") || scr.Contains("violencia de genero");
        if (exp.Contains("ejecución de sanciones") || exp.Contains("ejecucion de sanciones"))
            return scr.Contains("ejecución de sanciones") || scr.Contains("ejecucion de sanciones");
        if (exp.Contains("1er tribunal laboral") || exp.Contains("primer tribunal laboral"))
            return scr.Contains("1er tribunal laboral");
        if (exp.Contains("2do tribunal laboral") || exp.Contains("segundo tribunal laboral"))
            return scr.Contains("2do tribunal laboral");
        if (exp.Contains("3er tribunal laboral") || exp.Contains("tercer tribunal laboral"))
            return scr.Contains("3er tribunal laboral");

        return false;
    }

    // DJ-122: compara el Juzgado registrado en un expediente contra el nombre de
    // juzgado que publica ADISON cuando AMBOS son foráneos (ej. "PRIMERO CIVIL DE
    // NOGALES" vs "Juzgado 1ro Civil Nogales") — a diferencia de JuzgadoCoincide,
    // que solo tiene patrones para juzgados de Hermosillo, el formato de captura
    // del despacho para foráneos varía más ("JUZGADO DE PRIMERA INSTANCIA MIXTO DE
    // CANANEA" vs "MIXTO DE MAGDALENA" vs "PRIMERO CIVIL DE NOGALES"), así que se
    // compara por conjunto de palabras clave (ordinal + materia + municipio) en
    // vez de patrones fijos por cada combinación posible.
    internal static bool JuzgadoForaneoCoincide(string? juzgadoExpediente, string nombreJuzgadoAdison)
    {
        if (string.IsNullOrWhiteSpace(juzgadoExpediente)) return false;

        var tokensExpediente = TokensDeJuzgadoForaneo(juzgadoExpediente);
        var tokensAdison = TokensDeJuzgadoForaneo(nombreJuzgadoAdison);

        if (tokensExpediente.Count == 0 || tokensAdison.Count == 0) return false;

        // Todo lo que capturó el despacho debe aparecer en lo que publicó ADISON
        // (no al revés: ADISON a veces agrega palabras que el despacho no capturó,
        // como "Juzgado" al inicio).
        return tokensExpediente.All(t => tokensAdison.Contains(t));
    }

    private static readonly Dictionary<string, string> OrdinalesJuzgadoForaneo = new()
    {
        ["primero"] = "1ro", ["primer"] = "1ro", ["1o"] = "1ro",
        ["segundo"] = "2do",
        ["tercero"] = "3ro", ["tercer"] = "3ro",
        ["cuarto"] = "4to",
        ["quinto"] = "5to"
    };

    private static readonly HashSet<string> RellenoJuzgadoForaneo = new()
    {
        "juzgado", "de", "la", "lo", "el", "primera", "instancia", "distrito",
        "judicial", "del", "estado", "sonora", "con", "residencia", "en"
    };

    private static HashSet<string> TokensDeJuzgadoForaneo(string texto)
    {
        var normalizado = NormalizarTexto(texto).ToLowerInvariant();
        var palabras = System.Text.RegularExpressions.Regex.Split(normalizado, @"[^a-z0-9]+")
            .Where(p => p.Length > 0)
            .Select(p => OrdinalesJuzgadoForaneo.TryGetValue(p, out var abreviado) ? abreviado : p)
            .Where(p => !RellenoJuzgadoForaneo.Contains(p));
        return palabras.ToHashSet();
    }
}