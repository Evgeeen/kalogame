// Масса райдера (этап 4а, ТЗ §10/§16): масса райдера УЖЕ внутри общей массы
// рига (VmxConfig.mass = 185 кг: байк+райдер). Модель НЕ добавляет вторую
// массу, а перераспределяет центр масс системы:
//   • вперёд/назад — канал wShift (↑/↓, Sim.CurWeight): путь baseline
//     (rb.centerOfMass z = wShift·0.08 м) переведён сюда как riderFB·
//     riderFBLimit; фасад b.wShift синхронизируется (визуал/курга читают
//     то же значение);
//   • вбок — новый канал (Q/E, Sim.CurLean): физическое смещение массы
//     riderLat·riderLatLimit. Прежний канал b.balance (копил «склон»)
//     сохранён в VmxVehicle как игровое правило (TILT-краш, визуал);
//     команда Q/E теперь ОДНОВРЕМЕННО физически смещает массу — наклон
//     рига от сил больше не эмулируется «склонным» полем;
//   • стоя/сидя (вход Stand, Sim.CurStand): подъём COM на riderStandRise.
// Величины пределов (riderLatLimit/riderFBLimit/riderStandRise) — смещения
// СУМАРНОГО COM (калиброванная эквивалентность: масса райдера внутри 185 кг,
// перенос моделируется как перенос общего COM — так же, как baseline wShift).
// Статический экземпляр — как колёса/шины/подвеска; сброс — ResetStatics/
// Place/WalkStep.
namespace Vmx
{
    public static class RiderMass
    {
        public static double riderLat;   // боковое смещение, нормализ. −1..1 (физическое состояние)
        public static double riderFB;    // продольное смещение (wShift), нормализ. −1..1
        public static double stand;      // 0..1: 0 — сидя, 1 — стоя (сглажено)
        public static double latVel;     // скорость канала lat, 1/s
        public static double fbVel;      // скорость канала fb, 1/s

        public static void Reset()
        {
            riderLat = 0; riderFB = 0; stand = 0;
            latVel = 0; fbVel = 0;
        }
    }
}