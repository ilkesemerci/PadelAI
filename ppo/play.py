import sys
import numpy as np
import torch

from network import ActorCritic
from normalizer import RunningMeanStd
from unity_env import UnityMultiAgentEnv

CHECKPOINT = sys.argv[1] if len(sys.argv) > 1 else "runs/padel_sanity_01/final.pt"


def main():
    ckpt = torch.load(CHECKPOINT)
    print(f"Loaded {CHECKPOINT} (trained for {ckpt['env_steps']} steps)")

    env = UnityMultiAgentEnv(time_scale=1.0)           # real time, so you can watch

    net = ActorCritic(env.obs_dim, env.act_dim)
    net.load_state_dict(ckpt["net"])
    net.eval()

    obs_rms = RunningMeanStd(shape=(env.obs_dim,))
    obs_rms.load_state_dict(ckpt["obs_rms"])           # same normalization as during training

    obs = env.reset()
    try:
        while True:
            with torch.no_grad():
                mean = net.actor_mean(torch.as_tensor(obs_rms.normalize(obs)))
            obs, _, _, _, _ = env.step(np.clip(mean.numpy(), -1.0, 1.0))

            for ret, length, _ in env.pop_finished_episodes():
                print(f"episode finished: return {ret:6.1f} | length {length} decisions")
    except KeyboardInterrupt:
        print("Stopped.")
    finally:
        env.close()


if __name__ == "__main__":
    main()