using System.Collections;
using UnityEngine;

public class BallMovement : MonoBehaviour
{
    [Header("Movement Settings")]
    [SerializeField] private float _ballSpeed; // how fast will it go
    [SerializeField] private float _ballHeightOffset; // how high will it go
    [SerializeField] private float _maxBallDistance; // how further will it go

    public bool _goingHomeSide = true; // a flag for choosing the side
    public bool inclining = true;

    private float _initialY;

    void Start()
    {
        _initialY = transform.localPosition.y;
    }
    void FixedUpdate()
    {
        StartCoroutine(BallHorizontalMovingCoroutine());
        StartCoroutine(BallVerticalMovementCoroutine());

    }

    // Move the ball from side to side
    private IEnumerator BallHorizontalMovingCoroutine()
    {
        if (_goingHomeSide)
        {
            while(transform.localPosition.z < _maxBallDistance)
            {
                transform.Translate(0,0,_ballSpeed);
                yield return new WaitForSeconds(0.1f);
            }
            _goingHomeSide = false;
        }
        else
        {
            while(transform.localPosition.z > -_maxBallDistance)
            {
                transform.Translate(0,0,-_ballSpeed);
                yield return new WaitForSeconds(0.1f);
            }
            _goingHomeSide = true;
        }
    }

    // Adjust the ball's height 
    private IEnumerator BallVerticalMovementCoroutine()
    {
        while (true)
        {
            float rate = Mathf.Abs(transform.localPosition.z / _maxBallDistance);
            float height = _initialY + _ballHeightOffset - _ballHeightOffset * rate;

            transform.localPosition = new Vector3(transform.localPosition.x, height, transform.localPosition.z);

            yield return new WaitForSeconds(0.2f);
        }
        
    }

}
