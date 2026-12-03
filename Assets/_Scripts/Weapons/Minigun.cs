using UnityEngine;

//Same line shot as the Pistol; only the cadence changes: the longer the trigger is held, the faster it fires
public class Minigun : Pistol
{
    //Hold-to-fire requests arrive every 0.5/fireRate seconds; a longer silence means the trigger was released
    private const float SPIN_DOWN_GAP = 0.25f;

    private readonly MinigunSO minigunSO;
    private float spinStartTime;
    private float lastTriggerTime = float.NegativeInfinity;

    public Minigun(MinigunSO minigunSO, IWeaponTarget target) : base(minigunSO, target)
    {
        this.minigunSO = minigunSO;
    }

    protected override float OnTriggerPulled(float time)
    {
        if (time - lastTriggerTime > SPIN_DOWN_GAP)
        {
            spinStartTime = time;
        }
        lastTriggerTime = time;

        float spin = minigunSO.spinUpTime <= 0f ? 1f : Mathf.Clamp01((time - spinStartTime) / minigunSO.spinUpTime);
        return 1f / Mathf.Lerp(minigunSO.startFireRate, minigunSO.fireRate, spin);
    }
}
