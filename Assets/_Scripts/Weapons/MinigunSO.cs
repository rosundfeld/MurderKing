using UnityEngine;

//Friechinegun: crank-loaded minigun. Shoots like the pistol, but ramps from startFireRate up to fireRate while held.
[CreateAssetMenu(menuName = "Weapons/Minigun")]
public class MinigunSO : PistolSO
{
    [Header("Minigun")]
    [Tooltip("Shots per second on the first crank turn; fireRate is the max reached after spinUpTime")]
    [Min(0.01f)] public float startFireRate = 3f;
    [Tooltip("Seconds holding the trigger to reach the max fireRate")]
    [Range(0f, 1f)] public float spinUpTime = 1f;

    public override Weapon CreateWeapon(IWeaponTarget target)
    {
        return new Minigun(this, target);
    }
}
