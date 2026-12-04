using UnityEditor;
using UnityEngine;

//Menu "Murder King/Self-check das armas": asserts the ammo/cooldown rules shared by every Weapon
public static class WeaponSelfCheck
{
    private class FakeTarget : IWeaponTarget
    {
        public int ApplyConeBlast(Vector3 origin, Vector3 direction, float range, float halfAngle, float knockbackForce, float damage)
        {
            return 3;
        }
    }

    [MenuItem("Murder King/Self-check das armas")]
    public static void Run()
    {
        ShotgunSO shotgunSO = ScriptableObject.CreateInstance<ShotgunSO>();
        shotgunSO.clipSize = 2;
        shotgunSO.startingAmmo = 1;
        shotgunSO.fireRate = 1f;
        shotgunSO.reloadTime = 2f;
        Weapon weapon = shotgunSO.CreateWeapon(new FakeTarget());

        Debug.Assert(weapon.ShootWeapon(Vector3.zero, Vector3.forward, 0f, 0f, out int hitCount) && hitCount == 3 && weapon.IsEmpty, "shot spends ammo and reports hits");
        Debug.Assert(!weapon.ShootWeapon(Vector3.zero, Vector3.forward, 0f, 5f, out _), "empty clip does not shoot");
        Debug.Assert(weapon.Reload(5, 5f) == 2 && weapon.IsClipFull, "reload is clamped to the clip size");
        Debug.Assert(!weapon.ShootWeapon(Vector3.zero, Vector3.forward, 0f, 6f, out _), "cannot shoot while reloading");
        Debug.Assert(weapon.ShootWeapon(Vector3.zero, Vector3.forward, 0f, 7f, out _), "shoots after the reload time");
        Debug.Assert(!weapon.ShootWeapon(Vector3.zero, Vector3.forward, 0f, 7.5f, out _), "fire rate cooldown");
        Debug.Assert(weapon.ShootWeapon(Vector3.zero, Vector3.forward, 0f, 8f, out _) && weapon.IsEmpty, "shoots after the cooldown");

        Debug.Assert(shotgunSO.GetShellsPerReserveAmmo() == 0, "weapon without ammo sources takes no reserve ammo");
        shotgunSO.ammoSourceList.Add(new WeaponSO.AmmoSource { shells = 2 });
        shotgunSO.ammoSourceList.Add(new WeaponSO.AmmoSource { shells = 3 });
        Debug.Assert(shotgunSO.GetShellsPerReserveAmmo() == 3, "one reserve ammo loads like the best ammo ingredient");

        Object.DestroyImmediate(shotgunSO);

        //Minigun: 2 shots/s on the first crank, 10 shots/s after 1s held, back to slow after releasing
        MinigunSO minigunSO = ScriptableObject.CreateInstance<MinigunSO>();
        minigunSO.clipSize = 100;
        minigunSO.startingAmmo = 100;
        minigunSO.startFireRate = 2f;
        minigunSO.fireRate = 10f;
        minigunSO.spinUpTime = 1f;
        Weapon minigun = minigunSO.CreateWeapon(new FakeTarget());

        Debug.Assert(CountShots(minigun, 0f, 0.45f) == 1, "minigun starts slow");
        CountShots(minigun, 0.45f, 1f);
        int fullSpeedShots = CountShots(minigun, 1f, 2f);
        Debug.Assert(fullSpeedShots >= 9 && fullSpeedShots <= 11, "minigun reaches max fire rate after spinUpTime held: " + fullSpeedShots);
        Debug.Assert(CountShots(minigun, 3f, 3.45f) == 1, "minigun spins down after the trigger is released");

        Object.DestroyImmediate(minigunSO);
        Debug.Log("Self-check das armas terminou: sem erros de assert acima = OK");
    }

    //Holds the trigger from 'from' to 'to', pulling every 10ms
    private static int CountShots(Weapon weapon, float from, float to)
    {
        int shots = 0;
        for (float time = from; time < to; time += 0.01f)
        {
            if (weapon.ShootWeapon(Vector3.zero, Vector3.forward, 0f, time, out _))
                shots++;
        }
        return shots;
    }
}
