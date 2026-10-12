import numpy as np


class RunningMeanStd:
    """Running mean/variance of observations, updated batch by batch (parallel Welford algorithm)."""

    def __init__(self, shape, epsilon=1e-4):
        self.mean = np.zeros(shape, dtype=np.float64)
        self.var = np.ones(shape, dtype=np.float64)
        self.count = epsilon

    def update(self, x):
        x = np.asarray(x, dtype=np.float64)
        batch_mean = x.mean(axis=0)
        batch_var = x.var(axis=0)
        batch_count = x.shape[0]

        delta = batch_mean - self.mean
        total = self.count + batch_count
        new_mean = self.mean + delta * batch_count / total
        m2 = self.var * self.count + batch_var * batch_count + delta ** 2 * self.count * batch_count / total

        self.mean, self.var, self.count = new_mean, m2 / total, total

    def normalize(self, x, clip=10.0):
        return np.clip((x - self.mean) / np.sqrt(self.var + 1e-8), -clip, clip).astype(np.float32)

    def state_dict(self):
        return {"mean": self.mean, "var": self.var, "count": self.count}

    def load_state_dict(self, d):
        self.mean, self.var, self.count = d["mean"], d["var"], d["count"]


if __name__ == "__main__":
    rms = RunningMeanStd(shape=(2,))
    data = np.random.normal(loc=[5.0, -2.0], scale=[3.0, 0.5], size=(10_000, 2))
    for batch in np.split(data, 100):          # feed it in 100 batches, like during training
        rms.update(batch)
    print("mean:", rms.mean.round(2), " expected ~[5, -2]")
    print("std :", np.sqrt(rms.var).round(2), " expected ~[3, 0.5]")
    norm = rms.normalize(data)
    print("normalized mean:", norm.mean(axis=0).round(2), "std:", norm.std(axis=0).round(2), " expected ~0 and ~1")