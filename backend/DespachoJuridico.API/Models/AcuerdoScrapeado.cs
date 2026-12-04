namespace DespachoJuridico.API.Models;

public class AcuerdoScrapeado
{
    public int Id { get; set; }
    public int ExpedienteId { get; set; }
    public string NumeroExpediente { get; set; } = string.Empty;
    public int IdUnidad { get; set; }
    public string NombreJuzgado { get; set; } = string.Empty;
    public string Partes { get; set; } = string.Empty;
    public string Sintesis { get; set; } = string.Empty;
    public string SintesisHash { get; set; } = string.Empty;

    public DateOnly FechaAcuerdo { get; set; }
    public DateTime FechaDetectado { get; set; } = DateTime.UtcNow;
    public bool NotificacionEnviada { get; set; } = false;

    // Clasificación cruda que trae ADISON (ej. "Exp.", "Exh.", "Amp.", "Toca")
    public string? TipoAsunto { get; set; }

    // true cuando la síntesis del acuerdo menciona un exhorto (envío/recepción/
    // diligenciación); ADISON no expone el estado/ciudad destino, así que ese
    // dato se captura manualmente en CiudadDestino
    public bool EsExhorto { get; set; } = false;
    public string? CiudadDestino { get; set; }

    // true cuando el usuario lo capturó a mano (el scraper no lo detectó);
    // solo estos registros se pueden eliminar desde la UI
    public bool RegistradoManualmente { get; set; } = false;

    // Confianza del match foráneo ("Alta"/"Baja") — null para matches de Hermosillo,
    // que no pasan por esta verificación (ya se validan por juzgado). Fase 2.
    public string? Confianza { get; set; }

    // true cuando es un match foráneo de baja confianza: se guarda para poder
    // revisarlo después (el criterio no es perfecto — hay casos reales que salen
    // baja confianza por diferencias de formato), pero no se muestra en la UI
    // normal ni se envía correo. Fase 2.
    public bool Oculto { get; set; } = false;

    // DJ-99: true cuando un litigante lo descartó a mano desde la UI (distinto de
    // que el algoritmo lo haya ocultado por baja confianza) — también implica
    // Oculto=true, pero se guarda aparte para que ReevaluarOcultosAsync nunca lo
    // vuelva a mostrar ni notifique por error, sin depender de que su Confianza
    // se mantenga en "Baja" (que ni siquiera aplica: solo se puede descartar algo
    // que ya era visible). Quién y cuándo se registra en BitacoraCambios.
    public bool DescartadoManualmente { get; set; } = false;

    // true cuando ya se incluyó este acuerdo en el correo de "recordatorio pasivo"
    // de sugerencias Media sin resolver (RecordatorioAcuerdosPendientesService).
    // Se manda una sola vez por acuerdo, nunca se repite mientras siga sin resolver
    // — evitar fatiga de notificación pesa más que el riesgo de que se le olvide al
    // litigante; si lo confirma o descarta después, este campo ya no importa.
    public bool RecordatorioPendienteEnviado { get; set; } = false;

    // DJ-141: true cuando NotificacionEnviada=false es intencional (Promover con
    // notificar=false -- el litigante ya está al tanto por otro medio), no una
    // falla. Distingue "a propósito" de "falló" para que ReintentoNotificacionesService
    // nunca reintente -- ni mucho menos alerte -- sobre algo que se dejó así adrede.
    public bool NotificacionOmitida { get; set; } = false;

    // DJ-141: true cuando ReintentoNotificacionesService ya reintentó, volvió a
    // fallar, y avisó por correo al equipo (Auditoria:Destinatarios) -- una sola
    // alerta por acuerdo, nunca se repite en cada corrida del reintento mientras
    // siga sin resolver (mismo criterio que RecordatorioPendienteEnviado). El
    // equipo ya tiene visibilidad; de ahí en adelante se resuelve a mano (ej. con
    // Promover?notificar=false después de avisarle al litigante directamente).
    public bool AlertaReintentoEnviada { get; set; } = false;

    public Expediente Expediente { get; set; } = null!;
    public ICollection<AcuerdoVistoPorUsuario> VistosPor { get; set; } = new List<AcuerdoVistoPorUsuario>();
}