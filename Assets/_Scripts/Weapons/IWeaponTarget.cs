using UnityEngine;

//What a weapon can hit. Implemented by RatManager, so weapons never depend on it directly.
public interface IWeaponTarget
{
    //Pushes and damages everything inside the cone; returns how many were hit
    int ApplyConeBlast(Vector3 origin, Vector3 direction, float range, float halfAngle, float knockbackForce, float damage);
}
