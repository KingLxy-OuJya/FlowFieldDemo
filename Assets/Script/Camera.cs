using UnityEngine;

public class Camera01 : MonoBehaviour
{
    public Transform target;
    public float height = 10f;
    private void LateUpdate()
    {
        if(target != null)
        {
            transform.position = target.position + Vector3.up * height;
            transform.rotation = Quaternion.Euler(90f, 180f, 180f);
        }
    }
}
